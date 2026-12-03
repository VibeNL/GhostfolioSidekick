using GhostfolioSidekick.AI.Common;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace GhostfolioSidekick.PortfolioViewer.WASM.AI.WebLLM
{
	[method: System.Diagnostics.CodeAnalysis.SuppressMessage("Blocker Code Smell", "S4462:Calls to \"async\" methods should not be blocking", Justification = "Constructor")]
	public partial class WebLLMChatClient(IJSRuntime jsRuntime, ILogger<WebLLMChatClient> logger, IAiModelSelector modelSelector) : ICustomChatClient
	{
		private InteropInstance interopInstance = new();

		private IJSObjectReference? module;
		private static readonly JsonSerializerOptions options = new() { WriteIndented = false };

		// Cap tool output fed back to the model so small context windows (mobile) are not blown.
		public const int MaxToolOutputChars = 6000;
		public const int MaxHistoryMessages = 12;

		// JSON Schema for the tool-call envelope in SystemPromptWithFunctions; passed to WebLLM on retry so decoding is constrained to exactly this shape.
		public const string ToolCallEnvelopeSchema = """
{
	"type": "object",
	"properties": {
		"tool_calls": {
			"type": "array",
			"items": {
				"type": "object",
				"properties": {
					"id": { "type": "string" },
					"type": { "enum": ["function"] },
					"function": {
						"type": "object",
						"properties": {
							"name": { "type": "string" },
							"arguments": { "type": "string" }
						},
						"required": ["name", "arguments"]
					}
				},
				"required": ["id", "type", "function"]
			}
		}
	},
	"required": ["tool_calls"]
}
""";

		public ChatMode ChatMode { get; set; } = ChatMode.Chat;

		private const string SystemPromptWithFunctions = """
You can call functions to get data. Available functions (name, description, JSON-schema parameters):
[FUNCTIONS]
If a function is needed, reply with ONLY this JSON (one entry per call; "arguments" is a JSON-encoded STRING):
{"tool_calls":[{"id":"call_1","type":"function","function":{"name":"<name>","arguments":"{\"param\":\"value\"}"}}]}
Otherwise answer normally.
""";

		public async Task<ChatResponse> GetResponseAsync(
			IEnumerable<ChatMessage> messages,
			ChatOptions? options = null,
			CancellationToken cancellationToken = default)
		{
			return await GetStreamingResponseAsync(messages, options, cancellationToken).ToChatResponseAsync(cancellationToken);
		}

		public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
			IEnumerable<ChatMessage> messages,
			ChatOptions? options = null,
			[EnumeratorCancellation] CancellationToken cancellationToken = default)
		{
			ValidateInteropInstance();

			var materialized = messages.ToList();

			// The MAF function-invocation layer has just run the tools: let the model answer in prose without offering tools again.
			if (EndsWithToolResults(materialized) && options?.Tools?.Count > 0)
			{
				options = options.Clone();
				options.Tools = null;
			}

			var convertedMessages = PrepareMessages(materialized, options);
			if (IsEmptyMessageList(convertedMessages))
			{
				yield return new ChatResponseUpdate(ChatRole.Assistant, string.Empty);
				yield break;
			}

			// Thinking tokens are expensive on-device: skip them when the model only has to emit a tool-call JSON.
			var enableThinking = ChatMode == ChatMode.ChatWithThinking && !HasTools(options);

			// A malformed tool-call JSON is retried once, with a correction hint and the JS side constrained to JSON output.
			for (var attempt = 0; attempt <= 1; attempt++)
			{
				var retry = attempt == 1;
				var state = new StreamState { AllowRetry = !retry };
				var attemptMessages = retry
					? [.. convertedMessages, new ChatMessage(ChatRole.User, RetryHint)]
					: convertedMessages;
				var startTask = StartStreamingAsync(attemptMessages, enableThinking, retry, cancellationToken);

				try
				{
					await foreach (var update in ProcessStreamingResponseAsync(options, startTask, state, cancellationToken))
					{
						yield return update;
					}
				}
				finally
				{
					// Drop chunks left behind by a cancelled/failed stream (queue is shared between clones).
					interopInstance.WebLLMCompletions.Clear();
				}

				if (!state.Malformed)
				{
					yield break;
				}

				logger.LogWarning("Model produced a malformed tool call; retrying once with JSON-constrained output");
			}
		}

		private sealed class StreamState
		{
			public bool AllowRetry { get; init; }

			public bool Malformed { get; set; }
		}

		private const string RetryHint = "Your previous reply was not valid JSON. Reply again with ONLY the JSON object {\"tool_calls\":[...]} in the exact format specified.";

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
			var list = TrimHistory(FlattenToolMessages(messages).Where(x => !string.IsNullOrWhiteSpace(x.Text)).ToList());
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

		private static bool IsToolExchange(ChatMessage message)
		{
			return message.Contents.Any(c => c is FunctionCallContent or FunctionResultContent);
		}

		private static bool EndsWithToolResults(List<ChatMessage> messages)
		{
			return messages.Count > 0 && messages[^1].Contents.Any(c => c is FunctionResultContent);
		}

		// Tool calling is prompt-based: only the current exchange's results are replayed (as one user message); older exchanges are dropped.
		public static List<ChatMessage> FlattenToolMessages(IEnumerable<ChatMessage> messages)
		{
			var list = messages.ToList();
			var lastPlain = list.FindLastIndex(m => !IsToolExchange(m));
			var result = list.Take(lastPlain + 1).Where(m => !IsToolExchange(m)).ToList();

			var results = list.Skip(lastPlain + 1)
				.SelectMany(m => m.Contents.OfType<FunctionResultContent>())
				.Select(r => TruncateToolOutput(r.Result?.ToString() ?? "[Function returned null]"))
				.ToList();

			if (results.Count > 0)
			{
				result.Add(new ChatMessage(ChatRole.User, $"Here are the results from the data tools:\n\n{string.Join("\n\n", results)}\n\nPlease answer the original question using this data."));
			}

			return result;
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

		private Task StartStreamingAsync(List<ChatMessage> convertedMessages, bool enableThinking, bool jsonOnly, CancellationToken cancellationToken)
		{
			// The JS side is the source of truth (it may be running a lighter fallback); this is only the preferred default.
			var model = ResolveSelectedModel();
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
						enableThinking,
						jsonOnly ? ToolCallEnvelopeSchema : null
					);
				}
				catch (Exception ex)
				{
					logger.LogError(ex, "Failed to start WebLLM streaming completion");
					throw;
				}
			}, cancellationToken);
		}

		private string ResolveSelectedModel() =>
			string.Equals(modelSelector.SelectedId, AiModelCatalog.Auto, StringComparison.Ordinal)
				? AiModelCatalog.DefaultId
				: modelSelector.SelectedId;

		/// <summary>
		/// The model ID the JS engine actually has loaded — may be a lighter fallback than the selection.
		/// </summary>
		public async Task<string?> GetLoadedModelAsync()
		{
			try
			{
				return await (await GetModule()).InvokeAsync<string?>("getLoadedModelWebLLM");
			}
			catch (Exception)
			{
				throw;
			}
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
			ChatOptions? options,
			Task startTask,
			StreamState state,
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
					foreach (var finalUpdate in HandleStreamComplete(options, totalTextBuilder, state))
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

		private IEnumerable<ChatResponseUpdate> 		HandleStreamComplete(ChatOptions? options, StringBuilder totalTextBuilder, StreamState state)
		{
			if (!HasTools(options) || totalTextBuilder.Length == 0)
			{
				yield break;
			}

			var totalText = totalTextBuilder.ToString();
			if (!TryParseToolCalls(totalText, out var toolCalls))
			{
				if (state.AllowRetry && LooksLikeToolCall(totalText))
				{
					state.Malformed = true;
					yield break;
				}

				// Model responded with prose instead of a tool call — emit as-is
				yield return new ChatResponseUpdate(ChatRole.Assistant, ChatMessageContentHelper.ToDisplayText(totalText).Trim());
				yield break;
			}

			// Hand the calls to the MAF function-invocation layer, which runs the tools and calls us again with the results.
			var tools = options!.Tools!.OfType<AIFunction>().ToList();
			var normalized = toolCalls
				.Select(c => new FunctionCallContent(
					c.CallId,
					tools.Find(t => t.Name.Equals(c.Name, StringComparison.OrdinalIgnoreCase))?.Name ?? c.Name,
					c.Arguments))
				.ToList<AIContent>();

			yield return new ChatResponseUpdate(ChatRole.Assistant, normalized);
		}

		private static bool LooksLikeToolCall(string text)
		{
			// Static overloads are the only ones accepting a match timeout; ToString() returns the pattern.
			var visible = Regex.Replace(text, ThinkTagRegex.ToString(), string.Empty, ThinkTagRegex.Options, RegexMatchTimeout);
			return visible.Contains("tool_calls", StringComparison.Ordinal) && !Regex.IsMatch(visible, EmptyToolCallsPattern, RegexOptions.None, RegexMatchTimeout);
		}

		// An explicit empty list is a valid "no tool needed" reply, not a malformed call.
		private const string EmptyToolCallsPattern = "\"tool_calls\"\\s*:\\s*\\[\\s*\\]";

		// Model output can be large; bound regex execution so a pathological payload cannot stall the stream.
		private static readonly TimeSpan RegexMatchTimeout = TimeSpan.FromSeconds(1);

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
				var models = await modelSelector.GetPreferenceLadderAsync();
				await (await GetModule()).InvokeVoidAsync(
					"initializeWebLLM",
					models,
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
			return new WebLLMChatClient(jsRuntime, logger, modelSelector)
			{
				interopInstance = interopInstance,
				module = module,
				ChatMode = ChatMode,
			};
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
