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
	private selectedModels: string[] = [];

	constructor() { }

	// Callback for initialization progress
	private initProgressCallback = (initProgress: InitProgressReport): void => {
		console.log(initProgress);
		this.dotnetInstance?.invokeMethodAsync("ReportProgress", initProgress);
	};

	// Initialize the engine
	public async initialize(selectedModels: string[], dotnet: DotNetInstance): Promise<void> {
		// Fail early with a clear message instead of crashing on devices without WebGPU.
		if (!(navigator as any).gpu || !(await (navigator as any).gpu.requestAdapter())) {
			throw new Error("WebGPU is not available on this device/browser; the local AI model cannot run.");
		}
		this.dotnetInstance = dotnet; // Store the .NET instance
		this.selectedModels = selectedModels;
		await this.createEngine();
	}

	private async createEngine(): Promise<webllm.MLCEngine> {
		const engine = await webllm.CreateMLCEngine(
			this.selectedModels,
			{ initProgressCallback: this.initProgressCallback }, // engineConfig
		);
		this.engine = engine;
		return engine;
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

	// Stop GPU generation (e.g. user cancelled) so the device is freed immediately.
	// Best effort: once the device is lost there is nothing left to stop.
	public async interrupt(): Promise<void> {
		try {
			await this.engine?.interruptGenerate();
		} catch (error) {
			console.warn("Interrupting WebLLM generation failed:", error);
		}
	}

	// Stream completion
	// jsonSchema (a JSON Schema string) enables web-llm's json_object mode; it must be provided by the caller — without a schema the WASM grammar compiler crashes.
	public async completeStream(messages: Message[], modelId: string, enableThinking: boolean = false, jsonSchema?: string): Promise<void> {
		const engine = await this.ensureEngine();

		try {
			await this.runCompletion(engine, messages, modelId, enableThinking, jsonSchema);
		} catch (error) {
			console.error("Error during streaming completion:", error);
			if (!isDeviceLostError(error)) {
				// Surface the failure to .NET: otherwise the C# side waits forever for a stream that will never complete.
				throw error;
			}

			// The browser lost the WebGPU device and web-llm unloaded every model. Reload the engine
			// (weights are cached on disk, so this is fast) and retry the request once.
			console.warn("WebLLM lost its WebGPU device; reloading the model before retrying", error);
			let reloaded: webllm.MLCEngine;
			try {
				reloaded = await this.createEngine();
			} catch (reloadError) {
				console.error("Failed to reload WebLLM engine after device loss:", reloadError);
				throw new Error("The on-device AI model was interrupted by the browser and could not be reloaded. Please try again.");
			}

			try {
				await this.runCompletion(reloaded, messages, modelId, enableThinking, jsonSchema);
			} catch (retryError) {
				console.error("WebLLM retry after device loss failed:", retryError);
				throw new Error("The on-device AI model was interrupted by the browser (usually GPU memory pressure). Please try your question again.");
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

export async function completeStreamWebLLM(
	messages: Message[],
	modelId: string,
	enableThinking: boolean = false,
	jsonSchema?: string
): Promise<void> {
	await webLLMInteropInstance.completeStream(messages, modelId, enableThinking, jsonSchema);
}