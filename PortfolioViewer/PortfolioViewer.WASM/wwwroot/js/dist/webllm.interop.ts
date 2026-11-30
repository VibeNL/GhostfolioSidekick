import * as webllm from "https://esm.run/@mlc-ai/web-llm";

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

// WebLLM Module
export class WebLLMInterop {
	private engine: webllm.MLCEngine | undefined;
	private dotnetInstance: DotNetInstance | undefined;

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
		this.engine = await webllm.CreateMLCEngine(
			selectedModels,
			{ initProgressCallback: this.initProgressCallback }, // engineConfig
		);
	}

	// Stop GPU generation (e.g. user cancelled) so the device is freed immediately
	public async interrupt(): Promise<void> {
		await this.engine?.interruptGenerate();
	}

	// Stream completion
	public async completeStream(messages: Message[], modelId: string, enableThinking: boolean = false, jsonOnly: boolean = false): Promise<void> {
		if (!this.engine) {
			throw new Error("Engine is not initialized.");
		}

		try {
			const chunks = await this.engine.chat.completions.create({
				messages,
				temperature: 0,
				seed: 42,
				model: modelId,
				tool_choice: "auto",
				tools: undefined,
				response_format: jsonOnly ? { type: "json_object" } : undefined,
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
		} catch (error) {
			console.error("Error during streaming completion:", error);
			// Surface the failure to .NET: otherwise the C# side waits forever for a stream that will never complete.
			throw error;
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
	jsonOnly: boolean = false
): Promise<void> {
	await webLLMInteropInstance.completeStream(messages, modelId, enableThinking, jsonOnly);
}