using System.Net;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using GhostfolioSidekick.AI.Common;
using GhostfolioSidekick.PortfolioViewer.WASM.AI.ToolCalling;
using GhostfolioSidekick.PortfolioViewer.WASM.AI.WebLLM;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;

namespace GhostfolioSidekick.PortfolioViewer.WASM.AI.ServerInference
{
	/// <summary>
	/// Chat client that streams completions from the external OpenAI-compatible inference server proxied by the API service
	/// (Ollama, llama.cpp's llama-server, ...). Requests follow the OpenAI spec: completions name the model to use, resolved from
	/// the user's server-model selection or the first model the server reports.
	/// Tool calling uses the same prompt-based envelope as the WebLLM client, so both backends behave identically.
	/// </summary>
	public sealed class ServerInferenceChatClient(HttpClient httpClient, ILogger<ServerInferenceChatClient> logger, IAiModelSelector modelSelector, IAiServerModelSelector serverModelSelector) : ICustomChatClient
	{
		public const string ClientName = "ai-server";

		private const string ChatCompletionsPath = "v1/chat/completions";
		private const string ModelsStatePath = "v1/models/state";
		private const string ModelsSelectPath = "v1/models/select";

		private static readonly JsonSerializerOptions JsonObject = new() { PropertyNameCaseInsensitive = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

		public ChatMode ChatMode { get; set; } = ChatMode.Chat;

		/// <summary>Cached model id for the Auto selection (whatever the server serves by default); null while unresolved or unreachable.</summary>
		private string? _autoModelId;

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

			// The OpenAI spec requires the model to be named: use the user's pick, or Auto (whatever the server serves by default).
			var modelId = await ResolveModelIdAsync(cancellationToken);
			using var response = await SendCompletionWithModelFallbackAsync(messages, modelId, cancellationToken);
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

		// ResponseHeadersRead: stream tokens as they arrive instead of buffering the whole completion.
		private async Task<HttpResponseMessage> SendCompletionAsync(List<ChatMessage> messages, string? modelId, CancellationToken cancellationToken)
		{
			using var requestMessage = new HttpRequestMessage(HttpMethod.Post, ChatCompletionsPath)
			{
				Content = JsonContent.Create(BuildRequest(messages, modelId))
			};

			return await httpClient.SendAsync(requestMessage, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
		}

		/// <summary>
		/// Sends the completion; when the server rejects the named model (e.g. it was removed since the pick),
		/// clears the stale selection and retries once with whatever the server serves by default.
		/// </summary>
		private async Task<HttpResponseMessage> SendCompletionWithModelFallbackAsync(List<ChatMessage> messages, string? modelId, CancellationToken cancellationToken)
		{
			var response = await SendCompletionAsync(messages, modelId, cancellationToken);
			if (response.IsSuccessStatusCode || modelId is null || !IsModelRejection(response.StatusCode))
			{
				return response;
			}

			logger.LogWarning("Model '{Model}' was rejected with status {Status}; retrying with the server default", modelId, (int)response.StatusCode);
			await ClearServerSelectionAsync();
			_autoModelId = null;

			string? fallbackId;
			try
			{
				fallbackId = await ResolveModelIdAsync(cancellationToken);
			}
			catch
			{
				// The fallback probe failed: dispose the rejected response instead of leaking it.
				response.Dispose();
				throw;
			}

			if (string.Equals(fallbackId, modelId, StringComparison.Ordinal))
			{
				return response;
			}

			response.Dispose();
			return await SendCompletionAsync(messages, fallbackId, cancellationToken);
		}

		// The model property is omitted when unresolvable: some servers (llama.cpp) choke on a null/empty model, and the spec requires a name anyway.
		private static object BuildRequest(List<ChatMessage> messages, string? model)
		{
			var payload = messages.Select(m => new { role = m.Role.ToString().ToLowerInvariant(), content = m.Text }).ToList();
			return model is null ? new { messages = payload, stream = true } : new { model, messages = payload, stream = true };
		}

		/// <summary>
		/// True when the status means the server cannot find the requested model (OpenAI-compatible servers answer 404 for an unknown model, e.g. Ollama's "model not found").
		/// Other 4xx (e.g. 400 for a malformed request) are request errors, not model rejections: retrying or clearing the user's pick would not help.
		/// </summary>
		private static bool IsModelRejection(HttpStatusCode statusCode) => statusCode == HttpStatusCode.NotFound;

		/// <summary>
		/// Resolves the model id to send with a completion: the user's server-model pick wins; Auto uses the first model the server reports
		/// (OpenAI-compatible /v1/models via the API service). The Auto result is cached until a request rejects it or it was never resolved.
		/// </summary>
		private async Task<string?> ResolveModelIdAsync(CancellationToken cancellationToken)
		{
			var selected = serverModelSelector.SelectedId;
			if (!string.IsNullOrWhiteSpace(selected))
			{
				return selected;
			}

			if (_autoModelId is not null)
			{
				return _autoModelId;
			}

			var state = await FetchModelStateAsync(cancellationToken);
			_autoModelId = NormalizeModels(state).FirstOrDefault();
			return _autoModelId;
		}

		/// <summary>
		/// Returns the models the inference server can serve (Ollama: every pulled model; llama-server: its loaded model),
		/// or null when the server is unreachable or returns an invalid state — callers can tell "no models" from "couldn't ask".
		/// </summary>
		public async Task<IReadOnlyList<string>?> GetAvailableModelsAsync(CancellationToken cancellationToken = default)
		{
			var state = await FetchModelStateAsync(cancellationToken);
			return state is null ? null : NormalizeModels(state);
		}

		private async Task<ModelsState?> FetchModelStateAsync(CancellationToken cancellationToken = default)
		{
			try
			{
				using var response = await httpClient.GetAsync(ModelsStatePath, cancellationToken);
				if (!response.IsSuccessStatusCode)
				{
					return null;
				}

				return await response.Content.ReadFromJsonAsync<ModelsState>(JsonObject, cancellationToken);
			}
			catch (Exception ex) when (ex is HttpRequestException or JsonException)
			{
				logger.LogDebug(ex, "Could not read the inference server model state");
				return null;
			}
		}

		private static List<string> NormalizeModels(ModelsState? state)
		{
			var models = (state?.Available ?? []).Where(m => !string.IsNullOrWhiteSpace(m)).ToList();
			if (models.Count == 0 && !string.IsNullOrWhiteSpace(state?.Loaded))
			{
				models.Add(state!.Loaded!);
			}

			return models;
		}

		private async Task ClearServerSelectionAsync()
		{
			try
			{
				await serverModelSelector.SelectAsync("");
			}
			catch (Exception ex)
			{
				logger.LogDebug(ex, "Could not reset the server model selection");
			}
		}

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

		public async Task InitializeAsync(IProgress<InitializeProgress> OnProgress, CancellationToken cancellationToken = default)
		{
			OnProgress.Report(new InitializeProgress(0.0, "Checking server inference endpoint"));
			try
			{
				using var response = await httpClient.GetAsync(ModelsStatePath, cancellationToken);
				if (!response.IsSuccessStatusCode)
				{
					throw new InvalidOperationException($"Server inference endpoint is not ready (status {(int)response.StatusCode})");
				}

				var state = await response.Content.ReadFromJsonAsync<ModelsState>(JsonObject, cancellationToken);
				if (state is null)
				{
					throw new InvalidOperationException("Server inference returned an invalid model state.");
				}

				if (NormalizeModels(state).Count > 0)
				{
					// Any servable model satisfies startup: OpenAI-compatible servers load the requested model on demand
					// (Ollama) or already serve its loaded model (llama-server); nothing needs to be selected or downloaded.
					OnProgress.Report(new InitializeProgress(1.0, "Server inference ready"));
					return;
				}

				// Nothing available: run the selection flow, which surfaces operator guidance through SSE events when the server stays empty.
				var option = AiModelCatalog.ResolveForServer(modelSelector.SelectedId);
				await EnsureModelSelectedAsync(option, OnProgress, cancellationToken);

				OnProgress.Report(new InitializeProgress(1.0, "Server inference ready"));
			}
			catch (Exception ex) when (ex is HttpRequestException or JsonException or InvalidOperationException)
			{
				logger.LogError(ex, "Failed to initialize server inference");
				throw;
			}
		}

		public async Task<string?> GetLoadedModelAsync()
		{
			var state = await FetchModelStateAsync();
			if (state is null)
			{
				return null;
			}

			var available = NormalizeModels(state);
			if (available.Count == 0)
			{
				// Nothing loaded yet (bare server): report the model that initialization will select.
				return AiModelCatalog.ResolveForServer(modelSelector.SelectedId).GgufFile;
			}

			// Prefer the user's pick when the server still serves it, so the badge reflects what the next message will actually use.
			var selected = serverModelSelector.SelectedId;
			var picked = available.FirstOrDefault(m => string.Equals(m, selected, StringComparison.OrdinalIgnoreCase));
			return picked ?? available[0];
		}

		private async Task EnsureModelSelectedAsync(AiModelOption option, IProgress<InitializeProgress> OnProgress, CancellationToken cancellationToken)
		{
			OnProgress.Report(new InitializeProgress(0.05, $"Selecting {option.GgufFile} on the server"));

			using var request = new HttpRequestMessage(HttpMethod.Post, ModelsSelectPath)
			{
				Content = JsonContent.Create(new SelectModelRequest(option.GgufRepo, option.GgufFile), typeof(SelectModelRequest), null, JsonObject)
			};
			// ResponseHeadersRead: download/load progress events must stream while the server is still working.
			using var response = await httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
			if (!response.IsSuccessStatusCode)
			{
				throw new InvalidOperationException($"Failed to select model on the server (status {(int)response.StatusCode})");
			}

			await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
			using var reader = new StreamReader(stream, Encoding.UTF8);

			string? line;
			var currentEvent = "message";
			while ((line = await reader.ReadLineAsync(cancellationToken)) != null)
			{
				if (line.StartsWith("event:", StringComparison.Ordinal))
				{
					currentEvent = line["event:".Length..].Trim();
					continue;
				}

				if (!line.StartsWith("data:", StringComparison.Ordinal))
				{
					continue;
				}

				var data = line["data:".Length..].Trim();
				switch (currentEvent)
				{
					case "progress":
						ReportProgress(data, OnProgress);
						break;
					case "loaded":
						return;
					case "error":
						var error = JsonSerializer.Deserialize<ErrorPayload>(data, JsonObject);
						throw new InvalidOperationException(error?.Message ?? "Model selection failed on the server.");
				}

				currentEvent = "message"; // SSE: a data line ends the event.
			}

			throw new InvalidOperationException("Server closed the model selection stream before reporting a result.");
		}

		private static void ReportProgress(string data, IProgress<InitializeProgress> OnProgress)
		{
			var progress = JsonSerializer.Deserialize<SelectProgress>(data, JsonObject);
			if (progress is null)
			{
				return;
			}

			if (progress.Phase == "load")
			{
				OnProgress.Report(new InitializeProgress(0.90, "Loading model on the server"));
			}
			else if (progress.Phase == "download" && progress.Percent.HasValue)
			{
				OnProgress.Report(new InitializeProgress(0.05 + progress.Percent.Value * 0.75 / 100.0, $"Downloading model: {progress.Percent.Value}%"));
			}
		}

		private sealed record ModelsState(string? Loaded, List<string>? Downloaded, List<string>? Available);
		private sealed record SelectModelRequest(string Repo, string File);
		private sealed record SelectProgress(string? Phase, int? Percent);
		private sealed record ErrorPayload(string? Message);

		public ICustomChatClient Clone() => new ServerInferenceChatClient(httpClient, logger, modelSelector, serverModelSelector) { ChatMode = ChatMode };

		public void Dispose()
		{
			GC.SuppressFinalize(this);
		}
	}
}
