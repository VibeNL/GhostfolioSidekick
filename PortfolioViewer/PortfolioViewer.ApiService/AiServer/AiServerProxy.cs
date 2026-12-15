using System.Text.Json;

namespace GhostfolioSidekick.PortfolioViewer.ApiService.AiServer
{
	/// <summary>
	/// Proxies the OpenAI-compatible inference surface of an external server (llama.cpp's llama-server):
	/// chat completions are streamed through unchanged, and the loaded model is read from its /v1/models endpoint.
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

		/// <summary>
		/// Reads the model currently loaded on the external server from its OpenAI-compatible /v1/models endpoint.
		/// Returns null when the server reports no model; throws HttpRequestException when the server is unreachable or errors.
		/// </summary>
		internal static async Task<string?> TryGetLoadedModelAsync(HttpClient client, CancellationToken cancellationToken)
		{
			var response = await client.GetAsync(ModelsPath, cancellationToken);
			response.EnsureSuccessStatusCode();

			using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
			using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
			if (document.RootElement.TryGetProperty("data", out var data) &&
				data.ValueKind == JsonValueKind.Array &&
				data.GetArrayLength() > 0 &&
				data[0].TryGetProperty("id", out var id) &&
				id.ValueKind == JsonValueKind.String)
			{
				var modelId = id.GetString();

				// The server may report a path or an alias; the catalog matches on GGUF file names.
				return string.IsNullOrWhiteSpace(modelId) ? null : Path.GetFileName(modelId.Replace('\\', '/'));
			}

			return null;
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