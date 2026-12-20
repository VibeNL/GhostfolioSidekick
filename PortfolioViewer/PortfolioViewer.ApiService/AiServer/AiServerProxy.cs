using System.Text.Json;

namespace GhostfolioSidekick.PortfolioViewer.ApiService.AiServer
{
	/// <summary>
	/// Proxies the OpenAI-compatible inference surface of an external server (llama.cpp's llama-server or Ollama):
	/// chat completions are streamed through unchanged, and the servable models are read from the server's /v1/models endpoint.
	/// All routes live under /v1 and are guarded by <see cref="AiServerAuth"/>; the upstream URL comes from AiServerOptions.BaseUrl.
	/// </summary>
	public static class AiServerProxy
	{
		/// <summary>Name of the named HttpClient that targets the configured inference server.</summary>
		public const string ClientName = "ai-server-proxy";

		internal const string ModelsPath = "v1/models";
		private const string ChatCompletionsPath = "v1/chat/completions";

		/// <summary>Maps POST /v1/chat/completions as a streaming passthrough to the external inference server.</summary>
		public static void MapAiServerChatProxy(this WebApplication app)
		{
			app.MapPost(ChatCompletionsPath, async (HttpContext context, IHttpClientFactory httpClientFactory) =>
			{
				try
				{
					using var requestMessage = new HttpRequestMessage(HttpMethod.Post, ChatCompletionsPath)
					{
						Content = new StreamContent(context.Request.Body)
					};

					if (!string.IsNullOrEmpty(context.Request.ContentType))
					{
						requestMessage.Content.Headers.TryAddWithoutValidation("Content-Type", context.Request.ContentType);
					}

					using var response = await httpClientFactory.CreateClient(ClientName).SendAsync(requestMessage, HttpCompletionOption.ResponseHeadersRead, context.RequestAborted);

					context.Response.StatusCode = (int)response.StatusCode;
					if (response.Content.Headers.ContentType is not null)
					{
						context.Response.ContentType = response.Content.Headers.ContentType.ToString();
					}

					await using var upstreamStream = await response.Content.ReadAsStreamAsync(context.RequestAborted);
					await CopyWithFlushAsync(upstreamStream, context.Response.Body, context.RequestAborted);
				}
				catch (HttpRequestException) when (!context.Response.HasStarted)
				{
					// Upstream unreachable before any bytes were written: report a clean gateway error instead of a generic 500.
					context.Response.StatusCode = StatusCodes.Status502BadGateway;
				}
				catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
				{
					// The caller went away; nothing to report.
				}
			});
		}

		/// <summary>Upper bound for model-state probes: the proxy client has no timeout (streaming completions run for minutes), so short calls need their own cap.</summary>
		private static readonly TimeSpan ModelStateProbeTimeout = TimeSpan.FromSeconds(10);

		/// <summary>
		/// Reads the models the external server can serve from its OpenAI-compatible /v1/models endpoint
		/// (Ollama lists every pulled model; llama-server reports its loaded model).
		/// Returns an empty list when the server reports no models; throws HttpRequestException when the server is unreachable, errors, or does not respond within <see cref="ModelStateProbeTimeout"/>.
		/// </summary>
		internal static async Task<List<string>> TryGetAvailableModelsAsync(HttpClient client, CancellationToken cancellationToken)
		{
			using var probeCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
			probeCts.CancelAfter(ModelStateProbeTimeout);

			try
			{
				var response = await client.GetAsync(ModelsPath, probeCts.Token);
				response.EnsureSuccessStatusCode();

				using var stream = await response.Content.ReadAsStreamAsync(probeCts.Token);
				using var document = await JsonDocument.ParseAsync(stream, cancellationToken: probeCts.Token);
				if (document.RootElement.TryGetProperty("data", out var data) &&
					data.ValueKind == JsonValueKind.Array)
				{
					var models = new List<string>();
					foreach (var item in data.EnumerateArray())
					{
						if (item.TryGetProperty("id", out var id) &&
							id.ValueKind == JsonValueKind.String &&
							!string.IsNullOrWhiteSpace(id.GetString()))
						{
							// Keep the id verbatim: it is what the client sends back as `model` (e.g. Ollama tags, including hf.co paths).
							models.Add(id.GetString()!);
						}
					}

					return models;
				}

				return [];
			}
			catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested)
			{
				// The probe timed out against a server that accepted the connection but never responded: report it as unreachable so callers surface "not ready" instead of hanging.
				throw new HttpRequestException($"The inference server did not respond within {ModelStateProbeTimeout.TotalSeconds:0} seconds.", exception);
			}
		}

		/// <summary>
		/// Reads the model currently loaded on the external server from its OpenAI-compatible /v1/models endpoint.
		/// Returns null when the server reports no model; throws HttpRequestException when the server is unreachable, errors, or does not respond within <see cref="ModelStateProbeTimeout"/>.
		/// </summary>
		internal static async Task<string?> TryGetLoadedModelAsync(HttpClient client, CancellationToken cancellationToken)
		{
			var models = await TryGetAvailableModelsAsync(client, cancellationToken);
			return models.Count > 0 ? models[0] : null;
		}

		/// <summary>
		/// Copies the upstream stream to the response, flushing per chunk so SSE tokens reach the client as they arrive.
		/// </summary>
		private static async Task CopyWithFlushAsync(Stream source, Stream destination, CancellationToken cancellationToken)
		{
			var buffer = new byte[8192];
			int read;
			while ((read = await source.ReadAsync(buffer, cancellationToken)) > 0)
			{
				await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
				await destination.FlushAsync(cancellationToken);
			}
		}
	}
}