// Pinned: an unversioned import silently picks up upstream releases (see the json_object schema regression).
import * as webllm from "https://cdn.jsdelivr.net/npm/@mlc-ai/web-llm@0.2.89/+esm";

// Define types for the module
export interface DotNetInstance {
	invokeMethodAsync(methodName: string, ...args: any[]): Promise<void>;
}

export interface Message {
	role: string;
	content: string;
}

export interface InitProgressReport {
	progress: number;
	timeElapsed: number;
	text: string;
}

// Error signatures that mean web-llm lost its WebGPU device and unloaded all models. Mobile browsers
// reclaim the GPU context under memory pressure while a generation is in flight, which rejects any
// pending token readback with a raw "mapAsync ... unmapped" DOMException instead of a clean error.
const DEVICE_LOST_ERROR_PATTERNS = [
	"unmapped before mapping was resolved", // staging buffer destroyed mid-mapAsync by web-llm's dispose chain
	"device was lost",
	"device has been lost",
	"is not loaded",                        // engine already unloaded; the next request would fail the same way
];

function isDeviceLostError(error: unknown): boolean {
	const message = error instanceof Error ? error.message : String(error);
	return DEVICE_LOST_ERROR_PATTERNS.some(pattern => message.toLowerCase().includes(pattern));
}

// WebLLM Module
export class WebLLMInterop {
	private engine: webllm.MLCEngine | undefined;
	private dotnetInstance: DotNetInstance | undefined;
	// Ordered preference ladder (largest first) supplied by .NET.
	private selectedModels: string[] = [];
	// The model the engine actually has loaded — may be a lighter fallback than selectedModels[0].
	private loadedModelId: string | null = null;

	constructor() { }

	// Callback for initialization progress
	private initProgressCallback = (initProgress: InitProgressReport): void => {
		console.log(initProgress);
		this.dotnetInstance?.invokeMethodAsync("ReportProgress", initProgress);
	};

	// Initialize the engine. `selectedModels` is an ordered preference list (largest first): models are tried in order until one loads,
	// so a memory-constrained device transparently falls back to a lighter model.
	public async initialize(selectedModels: string[], dotnet: DotNetInstance): Promise<void> {
		// Fail early with a clear message instead of crashing on devices without WebGPU.
		if (!(navigator as any).gpu || !(await (navigator as any).gpu.requestAdapter())) {
			throw new Error("WebGPU is not available on this device/browser; the local AI model cannot run.");
		}

		if (!Array.isArray(selectedModels) || selectedModels.length === 0) {
			throw new Error("No AI models were provided for initialization.");
		}

		this.dotnetInstance = dotnet; // Store the .NET instance
		this.selectedModels = [...selectedModels];

		// A re-initialization (model switch) must not leak the previous engine's GPU memory.
		await this.disposeEngine();
		await this.createEngine();
	}

	private async disposeEngine(): Promise<void> {
		const engine = this.engine;
		this.engine = undefined;
		this.loadedModelId = null;

		if (engine) {
			try {
				await engine.unload();
			} catch (error) {
				console.warn("Failed to unload previous WebLLM engine:", error);
			}
		}
	}

	private async createEngine(): Promise<webllm.MLCEngine> {
		let lastError: unknown = null;

		for (const modelId of this.selectedModels) {
			try {
				const engine = await webllm.CreateMLCEngine(modelId, { initProgressCallback: this.initProgressCallback }); // engineConfig
				this.engine = engine;
				this.loadedModelId = modelId;

				if (modelId !== this.selectedModels[0]) {
					console.warn(`WebLLM loaded fallback model ${modelId} instead of preferred ${this.selectedModels[0]}`);
				}

				return engine;
			} catch (error) {
				lastError = error;
				console.error(`WebLLM failed to load ${modelId}:`, error);
			}
		}

		const reason = lastError instanceof Error ? lastError.message : String(lastError);
		throw new Error(`Failed to load any AI model (${this.selectedModels.join(", ")}): ${reason}`);
	}

	private async ensureEngine(): Promise<webllm.MLCEngine> {
		if (this.engine) {
			return this.engine;
		}

		if (this.selectedModels.length === 0) {
			throw new Error("Engine is not initialized.");
		}

		// The engine can be missing after a failed initialization or a browser-initiated unload.
		return await this.createEngine();
	}

	// Models smaller than the currently loaded one, in ladder order — the downgrade path after a device loss.
	private recoveryCandidates(): string[] {
		if (!this.loadedModelId || !this.selectedModels.includes(this.loadedModelId)) {
			return [];
		}

		const index = this.selectedModels.indexOf(this.loadedModelId);
		return this.selectedModels.slice(index + 1);
	}

	private async recoverEngineAfterDeviceLoss(): Promise<boolean> {
		for (const modelId of this.recoveryCandidates()) {
			try {
				// No progress callback: the UI must stay on the conversation, not flip back to "loading".
				const engine = await webllm.CreateMLCEngine(
			modelId,
			{ initProgressCallback: this.initProgressCallback }, // engineConfig
		);
				this.engine = engine;
				this.loadedModelId = modelId;
				console.warn(`WebLLM recovered with lighter model ${modelId}`);
				return true;
			} catch (error) {
				console.error(`WebLLM recovery with ${modelId} failed:`, error);
			}
		}

		return false;
	}

	// Stop GPU generation (e.g. user cancelled) so the device is freed immediately.
	// Best effort: once the device is lost there is nothing left to stop.
	public async interrupt(): Promise<void> {
		try {
			await this.engine?.interruptGenerate();
		} catch (error) {
			console.warn("Interrupting WebLLM generation failed:", error);
		}
	}

	// The model ID currently loaded in the engine, or null when no engine is up.
	public getLoadedModel(): string | null {
		return this.loadedModelId;
	}

	// Stream completion
	// jsonSchema (a JSON Schema string) enables web-llm's json_object mode; it must be provided by the caller — without a schema the WASM grammar compiler crashes.
	public async completeStream(messages: Message[], modelId: string, enableThinking: boolean = false, jsonSchema?: string): Promise<void> {
		const engine = await this.ensureEngine();

		try {
			await this.runCompletion(engine, messages, this.loadedModelId ?? modelId, enableThinking, jsonSchema);
		} catch (error) {
			console.error("Error during streaming completion:", error);
			if (!isDeviceLostError(error)) {
				// Surface the failure to .NET: otherwise the C# side waits forever for a stream that will never complete.
				throw error;
			}

			// The browser lost the WebGPU device and web-llm unloaded every model. Downgrade to a lighter model
			// (weights are cached on disk, so this is fast) and retry the request once.
			console.warn("WebLLM lost its WebGPU device; reloading with a lighter model before retrying", error);
			const recovered = await this.recoverEngineAfterDeviceLoss();
			if (!recovered) {
				this.engine = undefined; // force ensureEngine to walk the full ladder on the next request
				throw new Error("The on-device AI model was interrupted by the browser (usually GPU memory pressure) and could not be reloaded. Please try your question again.");
			}

			try {
				await this.runCompletion(this.engine!, messages, this.loadedModelId ?? modelId, enableThinking, jsonSchema);
			} catch (retryError) {
				console.error("WebLLM retry after device loss failed:", retryError);
				throw new Error("The on-device AI model was interrupted by the browser and could not be reloaded. Please try your question again.");
			}
		}
	}

	private async runCompletion(engine: webllm.MLCEngine, messages: Message[], modelId: string, enableThinking: boolean, jsonSchema?: string): Promise<void> {
		const chunks = await engine.chat.completions.create({
			messages,
			temperature: 0,
			seed: 42,
			model: modelId,
			tool_choice: "auto",
			tools: undefined,
			response_format: jsonSchema ? { type: "json_object", schema: jsonSchema } : undefined,
			stream: true, // Enable streaming
			stream_options: { include_usage: true },
			extra_body: {
				enable_thinking: enableThinking,
			},
		});

		for await (const chunk of chunks) {
			// Assuming chunk is of type Chunk (define below if needed)
			await this.dotnetInstance?.invokeMethodAsync("ReceiveChunkCompletion", chunk);
		}
	}
}

// Singleton instance of WebLLMInterop
const webLLMInteropInstance = new WebLLMInterop();

// Export the functions
export async function initializeWebLLM(selectedModels: string[], dotnet: DotNetInstance): Promise<void> {
	await webLLMInteropInstance.initialize(selectedModels, dotnet);
}

export async function interruptWebLLM(): Promise<void> {
	await webLLMInteropInstance.interrupt();
}

export function getLoadedModelWebLLM(): string | null {
	return webLLMInteropInstance.getLoadedModel();
}

export async function completeStreamWebLLM(
	messages: Message[],
	modelId: string,
	enableThinking: boolean = false,
	jsonSchema?: string
): Promise<void> {
	await webLLMInteropInstance.completeStream(messages, modelId, enableThinking, jsonSchema);
}