using GhostfolioSidekick.AI.Common;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace GhostfolioSidekick.PortfolioViewer.WASM.AI.ToolCalling
{
	/// <summary>
	/// Prompt-based tool-calling envelope shared by all chat backends (in-browser WebLLM and server-side inference).
	/// The model is instructed to reply with a JSON "tool_calls" object; these helpers prepare the messages,
	/// parse the streamed reply and turn it into MAF function-call content.
	/// </summary>
	public static partial class ToolEnvelope
	{
		// Cap tool output fed back to the model so small context windows (mobile) are not blown.
		public const int MaxToolOutputChars = 6000;
		public const int MaxHistoryMessages = 12;

		// JSON Schema for the tool-call envelope in SystemPromptWithFunctions; passed on retry so decoding is constrained to exactly this shape.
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

		private const string SystemPromptWithFunctions = """
You can call functions to get data. Available functions (name, description, JSON-schema parameters):
[FUNCTIONS]
If a function is needed, reply with ONLY this JSON (one entry per call; "arguments" is a JSON-encoded STRING):
{"tool_calls":[{"id":"call_1","type":"function","function":{"name":"<name>","arguments":"{\"param\":\"value\"}"}}]}
Otherwise answer normally.
""";

		/// <summary>Correction hint appended when the model produced a malformed tool-call JSON.</summary>
		public const string RetryHint = "Your previous reply was not valid JSON. Reply again with ONLY the JSON object {\"tool_calls\":[...]} in the exact format specified.";

		/// <summary>Shown to the user when the model still fails to produce valid tool-call JSON after the correction retry.</summary>
		public const string MalformedToolCallFallbackMessage = "Sorry, I couldn't process that request. Please try again.";

		private static readonly JsonSerializerOptions FunctionSchemaJsonOptions = new() { WriteIndented = false };

		// An explicit empty list is a valid "no tool needed" reply, not a malformed call.
		private const string EmptyToolCallsPattern = "\"tool_calls\"\\s*:\\s*\\[\\s*\\]";

		// Model output can be large; bound regex execution so a pathological payload cannot stall the stream.
		private static readonly TimeSpan RegexMatchTimeout = TimeSpan.FromSeconds(1);

		private static readonly Regex ThinkTagRegex = ThinkRegex();

		/// <summary>Mutable state for one streaming attempt: whether a retry is allowed and whether the model produced a malformed tool call.</summary>
		public sealed class ToolCallStreamState
		{
			public bool AllowRetry { get; init; }

			public bool Malformed { get; set; }
		}

		public static List<ChatMessage> PrepareMessages(IEnumerable<ChatMessage> messages, ChatOptions? options)
		{
			var list = TrimHistory(FlattenToolMessages(messages).Where(x => !string.IsNullOrWhiteSpace(x.Text)).ToList());
			var convertedMessages = list
				.Select((x, i) => i == list.Count - 1 ? Fix(x) : x)
				.Select(RemoveThink)
				.ToList();

			if (!string.IsNullOrWhiteSpace(options?.Instructions) &&
				!convertedMessages.Any(m => m.Role == ChatRole.System))
			{
				convertedMessages.Insert(0, new ChatMessage(ChatRole.System, options.Instructions));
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

		public static bool EndsWithToolResults(List<ChatMessage> messages)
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

		private static bool ShouldAddFunctionPrompt(ChatOptions? options) => HasTools(options);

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
				string fullJsonSpec = JsonSerializer.Serialize(completeRepresentation, FunctionSchemaJsonOptions);

				functionDefinitions.AppendLine(fullJsonSpec);
			}

			return functionDefinitions.ToString();
		}

		public static bool HasTools(ChatOptions? options) => options?.Tools is { Count: > 0 };

		/// <summary>
		/// Turns the accumulated stream text into final updates: either parsed tool calls (handed to the MAF
		/// function-invocation layer), a prose answer, or a malformed flag when a retry is allowed.
		/// </summary>
		public static IEnumerable<ChatResponseUpdate> HandleStreamComplete(ChatOptions? options, StringBuilder totalTextBuilder, ToolCallStreamState state, ILogger? logger = null)
		{
			if (!HasTools(options) || totalTextBuilder.Length == 0)
			{
				yield break;
			}

			var totalText = totalTextBuilder.ToString();
			if (!TryParseToolCalls(totalText, out var toolCalls, logger))
			{
				if (LooksLikeToolCall(totalText))
				{
					if (state.AllowRetry)
					{
						state.Malformed = true;
						yield break;
					}

					// Retry exhausted: never surface raw broken JSON as the reply.
					logger?.LogWarning("Model produced a malformed tool call after retry; emitting fallback message: {Text}", TruncateToolOutput(totalText));
					yield return new ChatResponseUpdate(ChatRole.Assistant, MalformedToolCallFallbackMessage);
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

		public static bool TryParseToolCalls(string content, out List<FunctionCallContent> toolCalls, ILogger? logger = null)
		{
			toolCalls = [];

			if (string.IsNullOrWhiteSpace(content))
			{
				return false;
			}

			// Strip think blocks produced by reasoning models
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
			if (!TryExtractFirstJsonObject(content, out var json))
			{
				return false;
			}

			content = json;

			try
			{
				using var doc = JsonDocument.Parse(content);
				return TryExtractToolCallsFromJson(doc, out toolCalls, logger);
			}
			catch (JsonException ex)
			{
				logger?.LogWarning(ex, "Failed to parse tool calls from content: {Content}", content);
				return false;
			}
			catch (Exception ex)
			{
				logger?.LogError(ex, "Unexpected error while parsing tool calls from content: {Content}", content);
				return false;
			}
		}

		private static bool TryExtractToolCallsFromJson(JsonDocument doc, out List<FunctionCallContent> toolCalls, ILogger? logger)
		{
			toolCalls = [];

			if (!doc.RootElement.TryGetProperty("tool_calls", out var toolCallsArray) ||
				toolCallsArray.ValueKind != JsonValueKind.Array)
			{
				return false;
			}

			foreach (var toolCall in toolCallsArray.EnumerateArray())
			{
				var functionCallContent = CreateFunctionCallContent(toolCall, logger);
				if (functionCallContent != null)
				{
					toolCalls.Add(functionCallContent);
				}
			}

			return toolCalls.Count > 0;
		}

		private static FunctionCallContent? CreateFunctionCallContent(JsonElement toolCall, ILogger? logger)
		{
			try
			{
				var function = toolCall.GetProperty("function");
				var id = toolCall.GetProperty("id").GetString() ?? Guid.NewGuid().ToString("N");
				var name = function.GetProperty("name").GetString() ?? string.Empty;
				var argumentsDict = ExtractFunctionArguments(function, logger);

				return new FunctionCallContent(id, name, argumentsDict ?? []);
			}
			catch (Exception ex)
			{
				logger?.LogWarning(ex, "Failed to create function call content from tool call");
				return null;
			}
		}

		private static Dictionary<string, object?>? ExtractFunctionArguments(JsonElement function, ILogger? logger)
		{
			if (!function.TryGetProperty("arguments", out var argumentsProperty))
			{
				return [];
			}

			return argumentsProperty.ValueKind switch
			{
				JsonValueKind.String => ParseArgumentsFromString(argumentsProperty.GetString(), logger),
				JsonValueKind.Object => ParseArgumentsFromObject(argumentsProperty),
				_ => []
			};
		}

		private static Dictionary<string, object?>? ParseArgumentsFromString(string? argumentsStr, ILogger? logger)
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
				logger?.LogWarning(ex, "Failed to parse function arguments as JSON string: {Arguments}", argumentsStr);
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

		public static string TruncateToolOutput(string output)
		{
			return output.Length <= MaxToolOutputChars
				? output
				: output[..MaxToolOutputChars] + "\n[output truncated]";
		}

		[GeneratedRegex(@"<think>.*?</think>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
		private static partial Regex ThinkRegex();

		/// <summary>
		/// Extracts the first balanced JSON object from text that may have surrounding prose.
		/// Brace counting is string-aware, so braces inside string literals do not affect the depth; a greedy regex would
		/// instead span to the last brace in the payload and swallow trailing prose.
		/// </summary>
		private static bool TryExtractFirstJsonObject(string content, out string json)
		{
			json = string.Empty;

			var start = content.IndexOf('{');
			if (start < 0)
			{
				return false;
			}

			var depth = 0;
			var inString = false;
			var escaped = false;

			for (var i = start; i < content.Length; i++)
			{
				var c = content[i];
				if (inString)
				{
					if (escaped)
						escaped = false;
					else if (c == '\\')
						escaped = true;
					else if (c == '"')
						inString = false;
					continue;
				}

				switch (c)
				{
					case '"':
						inString = true;
						break;
					case '{':
						depth++;
						break;
					case '}':
						depth--;
						if (depth == 0)
						{
							json = content[start..(i + 1)];
							return true;
						}
						break;
				}
			}

			return false;
		}
	}
}
