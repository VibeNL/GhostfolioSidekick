using GhostfolioSidekick.AI.Common;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace GhostfolioSidekick.PortfolioViewer.WASM.AI.WebLLM
{
	[method: System.Diagnostics.CodeAnalysis.SuppressMessage("Blocker Code Smell", "S4462:Calls to \"async\" methods should not be blocking", Justification = "Constructor")]
	public partial class WebLLMChatClient(IJSRuntime jsRuntime, ILogger<WebLLMChatClient> logger, Dictionary<ChatMode, string> modelIds) : ICustomChatClient
	{
		private InteropInstance interopInstance = new();

		private IJSObjectReference? module;
		private static readonly JsonSerializerOptions options = new() { WriteIndented = false };

		// Cap tool output fed back to the model so small context windows (mobile) are not blown.
		public const int MaxToolOutputChars = 6000;
		public const int MaxHistoryMessages = 12;

		public ChatMode ChatMode { get; set; } = ChatMode.Chat;

		private const string SystemPromptWithFunctions = """
You are an AI assistant that can answer questions or call functions to get specific information.

You have access to the following functions:

[FUNCTIONS]

If a user asks something that can be answered with a function, use a tool_calls array with per function an id, name and valid JSON arguments. If not, answer normally.
Do not respond with any other text than the tool_calls array when answering with a function.

IMPORTANT: Make sure the "arguments" value is a JSON-encoded STRING, not a JSON object directly. 
Use the format: "arguments": "{\"parameter1\": \"value\", \"parameter2\": true}"

Format function calls like this:
{ "tool_calls": [
    {
        "id": "call_abc123",
        "type": "function",
        "function": {
            "name": "MyFunction",
            "arguments": "{\"parameter1\": \"It is going up\",\"parameter2\": \"true\"}"
        }
    }
] }
""";

		public async Task<ChatResponse> GetResponseAsync(
			IEnumerable<ChatMessage> messages,
			ChatOptions? options = null,
			CancellationToken cancellationToken = default)
		{
			// Call GetStreamingResponseAsync
			var msg = new StringBuilder();
			await foreach (var response in GetStreamingResponseAsync(messages, options, cancellationToken))
			{
				msg.Append(response.Text);
			}

			// If no response was received, return an empty response
			return new ChatResponse(new ChatMessage(ChatRole.Assistant, msg.ToString()));
		}

		public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
			IEnumerable<ChatMessage> messages,
			ChatOptions? options = null,
			[EnumeratorCancellation] CancellationToken cancellationToken = default)
		{
			ValidateInteropInstance();

			var convertedMessages = PrepareMessages(messages, options);
			if (IsEmptyMessageList(convertedMessages))
			{
				yield return new ChatResponseUpdate(ChatRole.Assistant, string.Empty);
				yield break;
			}

			var startTask = StartStreamingAsync(convertedMessages, cancellationToken);

			try
			{
				await foreach (var update in ProcessStreamingResponseAsync(messages, options, startTask, cancellationToken))
				{
					yield return update;
				}
			}
			finally
			{
				// Drop chunks left behind by a cancelled/failed stream (queue is shared between clones).
				interopInstance.WebLLMCompletions.Clear();
			}
		}

		private void ValidateInteropInstance()
		{
			if (interopInstance == null)
			{
				throw new NotSupportedException();
			}
		}

		private static bool IsEmptyMessageList(List<ChatMessage> messages)
		{
			return messages.Count == 0;
		}

		private static List<ChatMessage> PrepareMessages(IEnumerable<ChatMessage> messages, ChatOptions? options)
		{
			var list = TrimHistory(messages.Where(x => !string.IsNullOrWhiteSpace(x.Text)).ToList());
			var convertedMessages = list
				.Select((x, i) => i == list.Count - 1 ? Fix(x) : x)
				.Select(RemoveThink)
				.ToList();

			if (!string.IsNullOrWhiteSpace(options?.Instructions) &&
				!convertedMessages.Any(m => m.Role == ChatRole.System))
			{
				convertedMessages.Insert(0, new ChatMessage(ChatRole.System, options!.Instructions));
			}

			if (ShouldAddFunctionPrompt(options))
			{
				convertedMessages.Add(CreateFunctionPromptMessage(options!));
			}

			return convertedMessages;
		}

		// Only the prompt is trimmed (the stored session history is untouched) so small context windows survive long chats.
		public static List<ChatMessage> TrimHistory(List<ChatMessage> list)
		{
			var system = list.Where(m => m.Role == ChatRole.System).ToList();
			var rest = list.Where(m => m.Role != ChatRole.System).ToList();
			if (rest.Count <= MaxHistoryMessages)
			{
				return list;
			}

			var window = rest.Skip(rest.Count - MaxHistoryMessages).ToList();
			var firstUser = window.FindIndex(m => m.Role == ChatRole.User);
			if (firstUser > 0)
			{
				window = window.Skip(firstUser).ToList();
			}

			return [.. system, .. window];
		}

		private static bool ShouldAddFunctionPrompt(ChatOptions? options)
		{
			return options?.Tools?.Any() == true;
		}

		private static ChatMessage CreateFunctionPromptMessage(ChatOptions options)
		{
			var functions = options.Tools!.OfType<AIFunction>().ToList();
			var functionDefinitions = BuildFunctionDefinitions(functions);
			return new ChatMessage(ChatRole.User, SystemPromptWithFunctions.Replace("[FUNCTIONS]", functionDefinitions));
		}

		private static string BuildFunctionDefinitions(List<AIFunction> functions)
		{
			var functionDefinitions = new StringBuilder();

			foreach (var aiFunction in functions)
			{
				// Combine the framework properties into a single payload
				var completeRepresentation = new
				{
					name = aiFunction.Name,
					description = aiFunction.Description,
					parameters = aiFunction.JsonSchema // Already a validated JsonElement
				};

				// Serialize the entire structure to JSON
				string fullJsonSpec = JsonSerializer.Serialize(completeRepresentation, options);

				functionDefinitions.AppendLine(fullJsonSpec);
			}

			return functionDefinitions.ToString();
		}

		private Task StartStreamingAsync(List<ChatMessage> convertedMessages, CancellationToken cancellationToken)
		{
			var model = modelIds[ChatMode];
			return Task.Run(async () =>
			{
				try
				{
					var jsModule = await GetModule();
					await using var registration = cancellationToken.Register(() => _ = InterruptAsync(jsModule));
					await jsModule.InvokeVoidAsync(
						"completeStreamWebLLM",
						InteropInstance.ConvertMessage(convertedMessages),
						model,
						ChatMode == ChatMode.ChatWithThinking,
						null
					);
				}
				catch (Exception ex)
				{
					logger.LogError(ex, "Failed to start WebLLM streaming completion");
					throw;
				}
			}, cancellationToken);
		}

		private async Task InterruptAsync(IJSObjectReference jsModule)
		{
			try
			{
				await jsModule.InvokeVoidAsync("interruptWebLLM");
			}
			catch (Exception ex)
			{
				logger.LogWarning(ex, "Failed to interrupt WebLLM generation");
			}
		}

		private async IAsyncEnumerable<ChatResponseUpdate> ProcessStreamingResponseAsync(
			IEnumerable<ChatMessage> originalMessages,
			ChatOptions? options,
			Task startTask,
			[EnumeratorCancellation] CancellationToken cancellationToken)
		{
			var totalTextBuilder = new StringBuilder();

			while (true)
			{
				var response = TryDequeueResponse();
				if (response == null)
				{
					// Fail fast instead of spinning forever when the JS side failed to start (e.g. out of GPU memory).
					if (startTask.IsFaulted)
					{
						await startTask;
					}

					await Task.Delay(10, cancellationToken);
					continue;
				}

				if (response.IsStreamComplete)
				{
					await foreach (var finalUpdate in HandleStreamComplete(originalMessages, options, totalTextBuilder, cancellationToken))
					{
						yield return finalUpdate;
					}
					yield break;
				}

				// Suppress raw tool-call JSON tokens — only emit when not in tool-calling mode
				var content = ExtractContentFromResponse(response);
				if (content != null)
				{
					totalTextBuilder.Append(content);
					if (!HasTools(options))
					{
						yield return CreateResponseUpdate(options, content);
					}
				}
			}
		}

		private WebLLMCompletion? TryDequeueResponse()
		{
			return interopInstance!.WebLLMCompletions.TryDequeue(out WebLLMCompletion? response)
				? response
				: null;
		}

		private async IAsyncEnumerable<ChatResponseUpdate> HandleStreamComplete(
			IEnumerable<ChatMessage> originalMessages,
			ChatOptions? options,
			StringBuilder totalTextBuilder,
			[EnumeratorCancellation] CancellationToken cancellationToken)
		{
			if (!HasTools(options) || totalTextBuilder.Length == 0)
			{
				yield break;
			}

			var totalText = totalTextBuilder.ToString();
			if (!TryParseToolCalls(totalText, out var toolCalls))
			{
				// Model responded with prose instead of a tool call — emit as-is
				yield return new ChatResponseUpdate(ChatRole.Assistant, ChatMessageContentHelper.ToDisplayText(totalText).Trim());
				yield break;
			}

			// Execute every tool and collect results
			var toolResults = new List<string>();
			foreach (var toolCall in toolCalls)
			{
				var output = await CallToolAsync(options!, toolCall.Name, toolCall.Arguments);
				toolResults.Add(output);
			}

			// Build synthesis conversation:
			// - original history (user question + prior assistant turns)
			// - a single User message that contains all tool results, asking the model to synthesize
			var combinedResults = string.Join("\n\n", toolResults);
			var synthesisMessages = new List<ChatMessage>(originalMessages)
			{
				new ChatMessage(ChatRole.User, $"Here are the results from the data tools:\n\n{combinedResults}\n\nPlease answer the original question using this data."),
			};

			// Second LLM call — no tools, so the model produces a natural language response
			await foreach (var update in GetStreamingResponseAsync(synthesisMessages, options: null, cancellationToken))
			{
				yield return update;
			}
		}

		private static string? ExtractContentFromResponse(WebLLMCompletion response)
		{
			if (response.Choices?.Length > 0)
			{
				return response.Choices[0].Delta?.Content;
			}
			return null;
		}

		private ChatResponseUpdate CreateResponseUpdate(ChatOptions? options, string content)
		{
			var role = HasTools(options) ? ChatRole.Tool : ChatRole.Assistant;
			logger.LogDebug("{Role}: {Message}", role, content);
			return new ChatResponseUpdate(role, content);
		}

		private static bool HasTools(ChatOptions? options)
		{
			return options?.Tools?.Any() ?? false;
		}

		private static readonly Regex ThinkTagRegex = ThinkRegex();

		private static readonly Regex JsonObjectRegex = JsonRegex();

		private bool TryParseToolCalls(string content, out List<Microsoft.Extensions.AI.FunctionCallContent> toolCalls)
		{
			toolCalls = [];

			if (string.IsNullOrWhiteSpace(content))
			{
				return false;
			}

			// Strip <think>...</think> blocks produced by reasoning models
			content = ThinkTagRegex.Replace(content, string.Empty);

			// Strip surrounding backtick code fences (e.g. ```json ... ```)
			content = content.Trim('`').Trim();

			// Remove optional language hint after opening fence (e.g. "json\n")
			if (content.StartsWith("json", StringComparison.OrdinalIgnoreCase))
			{
				content = content["json".Length..].TrimStart();
			}

			content = content.Trim('\'').Trim();

			// Extract the first JSON object from the text in case there is surrounding prose
			var jsonMatch = JsonObjectRegex.Match(content);
			if (!jsonMatch.Success)
			{
				return false;
			}

			content = jsonMatch.Value;

			try
			{
				using var doc = JsonDocument.Parse(content);
				return TryExtractToolCallsFromJson(doc, out toolCalls);
			}
			catch (JsonException ex)
			{
				logger.LogWarning(ex, "Failed to parse tool calls from content: {Content}", content);
				return false;
			}
			catch (Exception ex)
			{
				logger.LogError(ex, "Unexpected error while parsing tool calls from content: {Content}", content);
				return false;
			}
		}

		private bool TryExtractToolCallsFromJson(JsonDocument doc, out List<Microsoft.Extensions.AI.FunctionCallContent> toolCalls)
		{
			toolCalls = [];

			if (!doc.RootElement.TryGetProperty("tool_calls", out var toolCallsArray) ||
				toolCallsArray.ValueKind != JsonValueKind.Array)
			{
				return false;
			}

			foreach (var toolCall in toolCallsArray.EnumerateArray())
			{
				var functionCallContent = CreateFunctionCallContent(toolCall);
				if (functionCallContent != null)
				{
					toolCalls.Add(functionCallContent);
				}
			}

			return toolCalls.Count > 0;
		}

		private Microsoft.Extensions.AI.FunctionCallContent? CreateFunctionCallContent(JsonElement toolCall)
		{
			try
			{
				var function = toolCall.GetProperty("function");
				var id = toolCall.GetProperty("id").GetString() ?? Random.Shared.Next().ToString();
				var name = function.GetProperty("name").GetString() ?? string.Empty;
				var argumentsDict = ExtractFunctionArguments(function);

				return new Microsoft.Extensions.AI.FunctionCallContent(id, name, argumentsDict ?? []);
			}
			catch (Exception ex)
			{
				logger.LogWarning(ex, "Failed to create function call content from tool call");
				return null;
			}
		}

		private Dictionary<string, object?>? ExtractFunctionArguments(JsonElement function)
		{
			if (!function.TryGetProperty("arguments", out var argumentsProperty))
			{
				return [];
			}

			return argumentsProperty.ValueKind switch
			{
				JsonValueKind.String => ParseArgumentsFromString(argumentsProperty.GetString()),
				JsonValueKind.Object => ParseArgumentsFromObject(argumentsProperty),
				_ => []
			};
		}

		private Dictionary<string, object?>? ParseArgumentsFromString(string? argumentsStr)
		{
			if (string.IsNullOrEmpty(argumentsStr))
			{
				return [];
			}

			try
			{
				using var argDoc = JsonDocument.Parse(argumentsStr);
				return ConvertJsonElementToDictionary(argDoc.RootElement);
			}
			catch (JsonException ex)
			{
				logger.LogWarning(ex, "Failed to parse function arguments as JSON string: {Arguments}", argumentsStr);
				return new Dictionary<string, object?> { { "value", argumentsStr } };
			}
		}

		private static Dictionary<string, object?> ParseArgumentsFromObject(JsonElement argumentsProperty)
		{
			return ConvertJsonElementToDictionary(argumentsProperty);
		}

		private static Dictionary<string, object?> ConvertJsonElementToDictionary(JsonElement element)
		{
			var argumentsDict = new Dictionary<string, object?>();
			foreach (var prop in element.EnumerateObject())
			{
				argumentsDict[prop.Name] = prop.Value.ValueKind switch
				{
					JsonValueKind.String => prop.Value.GetString(),
					JsonValueKind.Number => prop.Value.TryGetInt64(out var l) ? l : prop.Value.GetDouble(),
					JsonValueKind.True => true,
					JsonValueKind.False => false,
					JsonValueKind.Null => null,
					_ => prop.Value.GetRawText()
				};
			}
			return argumentsDict;
		}

		private static ChatMessage RemoveThink(ChatMessage x)
		{
			return new ChatMessage(x.Role, ChatMessageContentHelper.ToDisplayText(x.Text)) { AuthorName = x.AuthorName };
		}

		private static ChatMessage Fix(ChatMessage x)
		{
			if (x.Role == ChatRole.Assistant)
			{
				return new ChatMessage(ChatRole.User, x.Text) { AuthorName = x.AuthorName };
			}

			return x;
		}

		public object? GetService(Type serviceType, object? serviceKey = null) => this;

		public async Task InitializeAsync(IProgress<InitializeProgress> OnProgress)
		{
			// Call the `initialize` function in the JavaScript module
			interopInstance.SetProgressReporter(OnProgress);
			try
			{
				await (await GetModule()).InvokeVoidAsync(
					"initializeWebLLM",
					modelIds.Select(x => x.Value).Distinct(),
					DotNetObjectReference.Create(interopInstance));
			}
			catch (Exception ex)
			{
				logger.LogError(ex, "Failed to initialize WebLLM module");
				throw;
			}
		}

		public static async Task<IJSObjectReference> LoadJsModuleAsync(IJSRuntime jsRuntime, string path)
		{
			try
			{
				return await jsRuntime.InvokeAsync<IJSObjectReference>(
					"import", path);
			}
			catch (Exception ex) when (ex is not OperationCanceledException)
			{
				throw;
			}
		}

		private async Task<IJSObjectReference> GetModule()
		{
			if (interopInstance == null)
			{
				throw new NotSupportedException("Interop instance is not initialized.");
			}

			module = await LoadJsModuleAsync(jsRuntime, "./js/dist/webllm.interop.js");
			if (module == null)
			{
				throw new NotSupportedException("Module is not initialized.");
			}

			return module;
		}

		public ICustomChatClient Clone()
		{
			return new WebLLMChatClient(jsRuntime, logger, modelIds)
			{
				interopInstance = interopInstance,
				module = module,
				ChatMode = ChatMode,
			};
		}

		private async Task<string> CallToolAsync(ChatOptions options, string name, IDictionary<string, object?>? arguments)
		{
			var tool = options.Tools?.OfType<AIFunction>()
				.FirstOrDefault(t => t.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

			if (tool == null)
			{
				logger.LogWarning("Tool with name '{ToolName}' not found.", name);
				return $"Tool '{name}' not found.";
			}

			try
			{
				var aiArgs = arguments != null ? new AIFunctionArguments(arguments) : null;
				var result = await tool.InvokeAsync(aiArgs);
				var output = result?.ToString() ?? "[Function returned null]";
				logger.LogInformation("Tool '{ToolName}' executed with {Length} chars of output", name, output.Length);
				return TruncateToolOutput(output);
			}
			catch (Exception ex)
			{
				logger.LogError(ex, "Error executing tool '{ToolName}' with arguments: {Arguments}", name, JsonSerializer.Serialize(arguments));
				return $"Error executing tool '{name}': {ex.Message}";
			}
		}

		public static string TruncateToolOutput(string output)
		{
			return output.Length <= MaxToolOutputChars
				? output
				: output[..MaxToolOutputChars] + "\n[output truncated]";
		}

		public void Dispose()
		{
			GC.SuppressFinalize(this);
		}

		[GeneratedRegex(@"<think>.*?</think>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
		private static partial Regex ThinkRegex();

		[GeneratedRegex(@"\{[\s\S]*\}", RegexOptions.Singleline)]
		private static partial Regex JsonRegex();
	}
}
