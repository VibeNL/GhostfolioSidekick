using System.Text.Json;
using GhostfolioSidekick.AI.Common;

namespace GhostfolioSidekick.PortfolioViewer.ApiService.AiServer
{
	/// <summary>
	/// Model management endpoints for the proxied inference server: reports which models the server can serve (OpenAI-compatible /v1/models)
	/// and validates catalog selections. The external server (Ollama, llama.cpp's llama-server, ...) is provisioned by its operator;
	/// this service cannot download or swap models on its behalf, so a selection succeeds when the server already
	/// serves any model and otherwise fails with guidance on how to make one available.
	/// </summary>
	public static class AiServerModelEndpoints
	{
		/// <summary>Maps the AI server model management endpoints onto the API service.</summary>
		public static void MapAiServerModelEndpoints(this WebApplication app)
		{
			app.MapGet("/v1/models/state", async (HttpContext context, IHttpClientFactory httpClientFactory) =>
			{
				try
				{
					// OpenAI-compatible servers list their servable models at /v1/models (Ollama: every pulled model, llama-server: its loaded model).
					var models = await AiServerProxy.TryGetAvailableModelsAsync(httpClientFactory.CreateClient(AiServerProxy.ClientName), context.RequestAborted);
					return Results.Json(new { loaded = models.FirstOrDefault(), downloaded = Array.Empty<string>(), available = models });
				}
				catch (Exception ex) when (ex is HttpRequestException or JsonException)
				{
					// Upstream unreachable or returned an invalid payload: report "not ready" so the client surfaces a clear error instead of hanging.
					return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
				}
			});

			app.MapPost("/v1/models/select", async (HttpContext context, IHttpClientFactory httpClientFactory) =>
			{
				SelectModelRequest? request;
				try
				{
					request = await context.Request.ReadFromJsonAsync<SelectModelRequest>(cancellationToken: context.RequestAborted);
				}
				catch (JsonException)
				{
					return Results.BadRequest(); // malformed or incomplete body
				}

				if (request is null || string.IsNullOrWhiteSpace(request.Repo) || string.IsNullOrWhiteSpace(request.File))
					return Results.BadRequest();

				// Only exact catalog repo/file pairs may be selected; anything else (including path traversal) is rejected.
				var option = AiModelCatalog.Options.FirstOrDefault(o => o.GgufRepo.Equals(request.Repo, StringComparison.OrdinalIgnoreCase));
				if (option is null || !option.GgufFile.Equals(request.File, StringComparison.OrdinalIgnoreCase))
					return Results.BadRequest();

				context.Response.ContentType = "text/event-stream";
				context.Response.Headers.CacheControl = "no-cache";

				try
				{
					await WriteEventAsync(context, "started", null);

					string? loaded;
					try
					{
						loaded = await AiServerProxy.TryGetLoadedModelAsync(httpClientFactory.CreateClient(AiServerProxy.ClientName), context.RequestAborted);
					}
					catch (HttpRequestException)
					{
						await WriteEventAsync(context, "error", new { message = "The inference server is unreachable." });
						return Results.Empty;
					}
					catch (JsonException)
					{
						// The stream already started, so the status cannot change anymore: report through an error event.
						await WriteEventAsync(context, "error", new { message = "The inference server returned an invalid model state." });
						return Results.Empty;
					}

					if (!string.IsNullOrEmpty(loaded))
					{
						// The operator decides which model the external server runs; any loaded model satisfies a selection.
						await WriteEventAsync(context, "loaded", new { file = loaded });
					}
					else
					{
						// Keep the guidance server-agnostic: the OpenAI-compatible surface is the same, only provisioning differs.
						var message = $"No model is available on the inference server. Make one available first — for Ollama: pull a model (e.g. ollama pull qwen3:4b); for llama-server: start it with a catalog model, e.g.: --hf-repo {option.GgufRepo} --hf-file {option.GgufFile}";
						await WriteEventAsync(context, "error", new { message });
					}
				}
				catch (OperationCanceledException)
				{
					// Client went away; nothing to report.
				}

				return Results.Empty;
			});
		}

		private static async Task WriteEventAsync(HttpContext context, string name, object? payload)
		{
			var data = payload is null ? "{}" : JsonSerializer.Serialize(payload);
			await context.Response.WriteAsync($"event: {name}\ndata: {data}\n\n", context.RequestAborted);

			// Flush per event: response buffering would otherwise delay the whole stream.
			await context.Response.Body.FlushAsync(context.RequestAborted);
		}

		private sealed record SelectModelRequest(string Repo, string File);
	}
}