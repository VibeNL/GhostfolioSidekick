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

// JSON Schema for the tool-call envelope WebLLMChatClient expects on a malformed-tool-call retry.
// Must stay in sync with SystemPromptWithFunctions in WebLLMChatClient.cs. web-llm's json_object mode
// requires this schema string; without it the WASM grammar compiler crashes with
// "Cannot pass non-string to stdstring".
const ToolCallEnvelopeSchema = JSON.stringify({
	type: "object",
	properties: {
		tool_calls: {
			type: "array",
			items: {
				type: "object",
				properties: {
					id: { type: "string" },
					type: { enum: ["function"] },
					function: {
						type: "object",
						properties: {
							name: { type: "string" },
							arguments: { type: "string" }
						},
						required: ["name", "arguments"]
					}
				},
				required: ["id", "type", "function"]
			}
		}
	},
	required: ["tool_calls"]
});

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
				response_format: jsonOnly ? { type: "json_object", schema: ToolCallEnvelopeSchema } : undefined,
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