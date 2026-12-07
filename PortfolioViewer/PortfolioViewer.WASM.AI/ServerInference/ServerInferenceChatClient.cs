using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using GhostfolioSidekick.AI.Common;
using GhostfolioSidekick.PortfolioViewer.WASM.AI.ToolCalling;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;

namespace GhostfolioSidekick.PortfolioViewer.WASM.AI.ServerInference
{
	/// <summary>
	/// Chat client that streams completions from the server-hosted dotLLM endpoint (OpenAI-compatible API).
	/// Tool calling uses the same prompt-based envelope as the WebLLM client, so both backends behave identically.
	/// </summary>
	public sealed class ServerInferenceChatClient(HttpClient httpClient, ILogger<ServerInferenceChatClient> logger) : ICustomChatClient
	{
		private const string ChatCompletionsPath = "v1/chat/completions";
		private const string ModelsPath = "v1/models";

		public ChatMode ChatMode { get; set; } = ChatMode.Chat;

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
			var materialized = messages.ToList();

			// The MAF function-invocation layer has just run the tools: let the model answer in prose without offering tools again.
			if (ToolEnvelope.EndsWithToolResults(materialized) && options?.Tools?.Count > 0)
			{
				options = options.Clone();
				options.Tools = null;
			}

			var convertedMessages = ToolEnvelope.PrepareMessages(materialized, options);
			if (convertedMessages.Count == 0)
			{
				yield return new ChatResponseUpdate(ChatRole.Assistant, string.Empty);
				yield break;
			}

			// A malformed tool-call JSON is retried once, with a correction hint.
			for (var attempt = 0; attempt <= 1; attempt++)
			{
				var retry = attempt == 1;
				var state = new ToolEnvelope.ToolCallStreamState { AllowRetry = !retry };
				var attemptMessages = retry
					? [.. convertedMessages, new ChatMessage(ChatRole.User, ToolEnvelope.RetryHint)]
					: convertedMessages;

				await foreach (var update in StreamCompletionAsync(attemptMessages, options, state, cancellationToken))
				{
					yield return update;
				}

				if (!state.Malformed)
				{
					yield break;
				}

				logger.LogWarning("Model produced a malformed tool call; retrying once with correction hint");
			}
		}

		private async IAsyncEnumerable<ChatResponseUpdate> StreamCompletionAsync(
			List<ChatMessage> messages,
			ChatOptions? options,
			ToolEnvelope.ToolCallStreamState state,
			[EnumeratorCancellation] CancellationToken cancellationToken)
		{
			var totalTextBuilder = new StringBuilder();

			using var response = await httpClient.PostAsJsonAsync(ChatCompletionsPath, BuildRequest(messages), cancellationToken);
			if (!response.IsSuccessStatusCode)
			{
				throw new HttpRequestException($"Server inference request failed with status {(int)response.StatusCode}");
			}

			await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
			using var reader = new StreamReader(stream);

			string? line;
			while ((line = await reader.ReadLineAsync(cancellationToken)) != null)
			{
				if (!line.StartsWith("data: ", StringComparison.Ordinal))
				{
					continue;
				}

				var payload = line["data: ".Length..].Trim();
				if (payload == "[DONE]")
				{
					break;
				}

				var content = ExtractDeltaContent(payload);
				if (content != null)
				{
					totalTextBuilder.Append(content);
					if (!ToolEnvelope.HasTools(options))
					{
						yield return new ChatResponseUpdate(ChatRole.Assistant, content);
					}
				}
			}

			foreach (var finalUpdate in ToolEnvelope.HandleStreamComplete(options, totalTextBuilder, state, logger))
			{
				yield return finalUpdate;
			}
		}

		private static object BuildRequest(List<ChatMessage> messages) => new
		{
			messages = messages.Select(m => new { role = m.Role.ToString().ToLowerInvariant(), content = m.Text }).ToList(),
			stream = true,
		};

		private static string? ExtractDeltaContent(string payload)
		{
			try
			{
				using var document = JsonDocument.Parse(payload);
				if (document.RootElement.TryGetProperty("choices", out var choices) &&
					choices.ValueKind == JsonValueKind.Array &&
					choices.GetArrayLength() > 0 &&
					choices[0].TryGetProperty("delta", out var delta) &&
					delta.TryGetProperty("content", out var content) &&
					content.ValueKind == JsonValueKind.String)
				{
					return content.GetString();
				}
			}
			catch (JsonException)
			{
				// Skip malformed SSE payloads; the stream terminator or a later chunk decides.
			}

			return null;
		}

		public object? GetService(Type serviceType, object? serviceKey = null) => this;

		public async Task InitializeAsync(IProgress<InitializeProgress> OnProgress)
		{
			OnProgress.Report(new InitializeProgress(0, "Checking server inference endpoint"));
			try
			{
				using var response = await httpClient.GetAsync(ModelsPath);
				if (!response.IsSuccessStatusCode)
				{
					throw new InvalidOperationException($"Server inference endpoint is not ready (status {(int)response.StatusCode})");
				}

				OnProgress.Report(new InitializeProgress(100, "Server inference ready"));
			}
			catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException)
			{
				logger.LogError(ex, "Failed to reach server inference endpoint");
				throw;
			}
		}

		public async Task<string?> GetLoadedModelAsync()
		{
			try
			{
				using var response = await httpClient.GetAsync(ModelsPath);
				if (!response.IsSuccessStatusCode)
				{
					return null;
				}

				var body = await response.Content.ReadAsStringAsync();
				using var document = JsonDocument.Parse(body);
				if (document.RootElement.TryGetProperty("data", out var data) &&
					data.ValueKind == JsonValueKind.Array)
				{
					foreach (var model in data.EnumerateArray())
					{
						return model.TryGetProperty("id", out var id) ? id.GetString() : null;
					}
				}
			}
			catch (Exception ex) when (ex is HttpRequestException or JsonException)
			{
				logger.LogWarning(ex, "Failed to query server inference models");
			}

			return null;
		}

		public ICustomChatClient Clone() => new ServerInferenceChatClient(httpClient, logger) { ChatMode = ChatMode };

		public void Dispose()
		{
			GC.SuppressFinalize(this);
		}
	}
}
