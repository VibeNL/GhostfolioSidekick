using DotLLM.Server;
using GhostfolioSidekick.AI.Common;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace GhostfolioSidekick.PortfolioViewer.ApiService.AiServer
{
	/// <summary>
	/// Model management endpoints for the dotLLM server: reports which model is loaded and which GGUF files are already
	/// downloaded, and selects a model (downloading it when missing) with progress streamed as SSE.
	/// </summary>
	public static class AiServerModelEndpoints
	{
		/// <summary>Maps the AI server model management endpoints onto the API service.</summary>
		public static void MapAiServerModelEndpoints(this WebApplication app)
		{
			var logger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("GhostfolioSidekick.PortfolioViewer.ApiService.AiServer");

			// One selection at a time: model swaps dispose the loaded model, so concurrent selects would race on it.
			var selectGate = new SemaphoreSlim(1, 1);

			app.MapGet("/v1/models/state", (ServerState state, IGgufModelStore store) => Results.Json(new
			{
				loaded = AiServerModels.LoadedGgufFile(state),
				downloaded = store.ListLocalModels()
					.Select(m => Path.GetFileName(m.FullPath))
					.OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
					.ToList()
			}));

			app.MapPost("/v1/models/select", async (HttpContext context, ServerState state, IGgufModelStore store) =>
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

				// Only exact catalog repo/file pairs may be selected; anything else (including path traversal) is rejected before the stream starts.
				var option = AiModelCatalog.Options.FirstOrDefault(o => o.GgufRepo.Equals(request.Repo, StringComparison.OrdinalIgnoreCase));
				if (option is null || !option.GgufFile.Equals(request.File, StringComparison.OrdinalIgnoreCase))
					return Results.BadRequest();

				// Canonical catalog values flow downstream so a wrong-case request cannot fail late.
				var repo = option.GgufRepo;
				var file = option.GgufFile;

				context.Response.ContentType = "text/event-stream";
				context.Response.Headers.CacheControl = "no-cache";

				var sse = new SseStreamWriter(context);

				try
				{
					await sse.WriteEventAsync("started", null);

					await selectGate.WaitAsync(context.RequestAborted);
					try
					{
						if (file.Equals(AiServerModels.LoadedGgufFile(state), StringComparison.OrdinalIgnoreCase))
						{
							await sse.WriteEventAsync("loaded", new { file });
							return Results.Empty;
						}

						string modelPath;
						try
						{
							// Progress frames are drained on the request thread so the downloader's callback never blocks on response I/O.
							var drainProgress = sse.DrainProgressEventsAsync();
							try
							{
								// The token reaches the downloader itself so a client disconnect cancels pending HTTP/file work and releases selectGate.
								modelPath = await Task.Run(() => store.EnsureDownloadedAsync(repo, file, logger, progress: sse, cancellationToken: context.RequestAborted), context.RequestAborted);
							}
							finally
							{
								sse.CompleteProgressEvents();

								// Drain before the next event so buffered progress frames keep their order; a client disconnect surfaces as OperationCanceledException.
								await drainProgress;
							}
						}
						catch (Exception ex) when (ex is not OperationCanceledException)
						{
							logger.LogError(ex, "AI server model download failed for {Repo}/{File}", repo, file);
							await sse.WriteEventAsync("error", new { message = $"Model download failed: {ex.Message}" });
							return Results.Empty;
						}

						await sse.WriteEventAsync("progress", new { phase = "load" });
						logger.LogInformation("Loading AI server model {File} on the server", file);
						try
						{
							await AiServerModels.SwapModelAsync(state, modelPath, context.RequestAborted);
						}
						catch (Exception ex) when (ex is not OperationCanceledException)
						{
							logger.LogError(ex, "AI server model load failed for {File}", file);
							await sse.WriteEventAsync("error", new { message = $"Failed to load model: {ex.Message}" });
							return Results.Empty;
						}

						logger.LogInformation("AI server model loaded: {File}", file);
						await sse.WriteEventAsync("loaded", new { file });
					}
					finally
					{
						selectGate.Release();
					}
				}
				catch (OperationCanceledException)
				{
					// Client went away; nothing to report.
				}

				return Results.Empty;
			});
		}

		private sealed record SelectModelRequest(string Repo, string File);

		/// <summary>
		/// Writes SSE events for the model selection stream and reports download progress as percent-bucketed events.
		/// Progress frames are queued by the downloader's callback thread and drained on the request thread, so no
		/// sync-over-async bridge blocks the download; all writes are serialized so events never interleave.
		/// </summary>
		private sealed class SseStreamWriter : IProgress<(long BytesDownloaded, long? TotalBytes)>
		{
			private readonly SemaphoreSlim _gate = new(1, 1);
			private readonly HttpContext _context;
			private int _lastBucket;

			// Bucketing caps the queue at ~20 frames per download, so an unbounded channel cannot grow without bound.
			private readonly Channel<string> _progressEvents = Channel.CreateUnbounded<string>();

			public SseStreamWriter(HttpContext context) => _context = context;

			/// <summary>Called from the downloader's thread: queue a progress frame without blocking on response I/O.</summary>
			public void Report((long BytesDownloaded, long? TotalBytes) value)
			{
				var (bytes, total) = value;
				if (total is null or <= 0)
					return;

				var bucket = (int)(bytes * 20 / total.Value); // one event per 5%
				if (bucket <= _lastBucket)
					return;
				_lastBucket = bucket;

				_progressEvents.Writer.TryWrite(FormatEvent("progress", new { phase = "download", percent = bucket * 5 }));
			}

			public async Task WriteEventAsync(string name, object? payload) => await WriteFrameAsync(FormatEvent(name, payload));

			/// <summary>Completes the progress queue so <see cref="DrainProgressEventsAsync"/> finishes after the last frame.</summary>
			public void CompleteProgressEvents() => _progressEvents.Writer.TryComplete();

			/// <summary>Writes queued progress frames to the response until the writer is completed.</summary>
			public async Task DrainProgressEventsAsync()
			{
				await foreach (var frame in _progressEvents.Reader.ReadAllAsync(_context.RequestAborted))
				{
					await WriteFrameAsync(frame);
				}
			}

			private static string FormatEvent(string name, object? payload)
			{
				var data = payload is null ? "{}" : JsonSerializer.Serialize(payload);
				return $"event: {name}\ndata: {data}\n\n";
			}

			private async Task WriteFrameAsync(string frame)
			{
				await _gate.WaitAsync(_context.RequestAborted).ConfigureAwait(false);
				try
				{
					await _context.Response.WriteAsync(frame, _context.RequestAborted).ConfigureAwait(false);
					// Flush per event: development response buffering (64KB) would otherwise delay the whole stream.
					await _context.Response.Body.FlushAsync(_context.RequestAborted).ConfigureAwait(false);
				}
				finally
				{
					_gate.Release();
				}
			}
		}
	}
}
