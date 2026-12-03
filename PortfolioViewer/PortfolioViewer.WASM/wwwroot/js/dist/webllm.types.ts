declare module "https://cdn.jsdelivr.net/npm/@mlc-ai/web-llm@0.2.89/+esm" {
    export interface MLCEngine {
        interruptGenerate(): Promise<void>;
        unload(): Promise<void>;
        chat: {
            completions: {
                create(options: ChatCompletionRequest): AsyncGenerator<ChatCompletionChunk>;
            };
        };
    }

    export function CreateMLCEngine(
        model: string | string[],
        engineConfig: {
            initProgressCallback: (progress: any) => void,
        },
        modelConfig?: {
            sliding_window_size?: number;
            attention_sink_size?: number;
            context_window_size?: number;
        }
    ): Promise<MLCEngine>;

    interface Message {
        role: string;
        content: string;
    }

    interface ChatCompletionChunk {
        choices: any;
        usage?: any;
    }

    interface ChatCompletionRequest {
        messages: Message[];
        temperature: number;
        seed: number;
        model: string;
        stream: boolean;
        stream_options: { include_usage: boolean };
        tool_choice?: string;
        tools?: Array<ChatCompletionTool>;
        response_format?: { type: "json_object"; schema?: string };
        extra_body?: {
            enable_thinking?: boolean;
        };
    }

    interface ChatCompletionTool {
        function: FunctionDefinition;
        type: "function";
    }

    interface FunctionDefinition {
        name: string;
        description?: string;
        parameters?: FunctionParameters;
    }

    type FunctionParameters = Record<string, unknown>;
}