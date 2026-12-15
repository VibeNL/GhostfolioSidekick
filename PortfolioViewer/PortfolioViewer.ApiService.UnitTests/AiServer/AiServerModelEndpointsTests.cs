using AwesomeAssertions;
using DotLLM.HuggingFace;
using DotLLM.Server;
using GhostfolioSidekick.PortfolioViewer.ApiService.AiServer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using System.Net;
using System.Text.Json;
using Xunit.v3;

namespace GhostfolioSidekick.PortfolioViewer.ApiService.UnitTests.AiServer
{
	/// <summary>
	/// Tests for the model management endpoints (GET /v1/models/state, POST /v1/models/select).
	/// A bare dotLLM ServerState and a fake model store are hosted on TestServer: no model is ever loaded or downloaded.
	/// </summary>
	public class AiServerModelEndpointsTests : IAsyncLifetime, IAsyncDisposable
	{
		private WebApplication _app;
		private HttpClient _client;
		private ServerState _state;

		public async ValueTask InitializeAsync()
		{
			var builder = WebApplication.CreateBuilder(new WebApplicationOptions { Args = Array.Empty<string>() });
			builder.Logging.ClearProviders();
			builder.WebHost.UseTestServer();
			_state = ServerStartup.CreateBareState(new ServerOptions { Model = "" });
			builder.Services.AddSingleton(_state);
			builder.Services.AddSingleton<IGgufModelStore>(new FakeGgufModelStore());

			_app = builder.Build();
			_app.MapAiServerModelEndpoints();
			await _app.StartAsync(TestContext.Current.CancellationToken);
			_client = _app.GetTestClient();
		}

		private static StringContent Json(string body) => new(body, System.Text.Encoding.UTF8, new System.Net.Http.Headers.MediaTypeHeaderValue("application/json"));

		public async ValueTask DisposeAsync()
		{
			_state.Dispose();
			await _app.DisposeAsync();
		}

		[Fact]
		public async Task ModelsState_BareState_ReturnsNoLoadedModel()
		{
			var response = await _client.GetAsync("/v1/models/state", TestContext.Current.CancellationToken);

			response.StatusCode.Should().Be(HttpStatusCode.OK);
			using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
			doc.RootElement.GetProperty("loaded").ValueKind.Should().Be(JsonValueKind.Null);
			doc.RootElement.GetProperty("downloaded").ValueKind.Should().Be(JsonValueKind.Array);
		}

		[Fact]
		public async Task SelectModel_MissingFields_ReturnsBadRequest()
		{
			var response = await _client.PostAsync("/v1/models/select", Json("{}"), TestContext.Current.CancellationToken);

			response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
		}

		[Fact]
		public async Task SelectModel_MalformedJsonBody_ReturnsBadRequest()
		{
			var response = await _client.PostAsync("/v1/models/select", Json("not json at all"), TestContext.Current.CancellationToken);

			response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
		}

		[Theory]
		[InlineData("ghostfolio-sidekick-ci/nonexistent-model-repo", "Qwen3-0.6B-Q8_0.gguf")] // unknown repo
		[InlineData("ggml-org/Qwen3-0.6B-GGUF", "../../evil.gguf")] // path traversal file
		[InlineData("ggml-org/Qwen3-0.6B-GGUF", "Qwen3-4B-Q4_K_M.gguf")] // file belongs to a different catalog option
		public async Task SelectModel_NotInCatalog_ReturnsBadRequest(string repo, string file)
		{
			var response = await _client.PostAsync("/v1/models/select", Json(JsonSerializer.Serialize(new { repo, file })), TestContext.Current.CancellationToken);

			response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
		}

		[Fact]
		public async Task SelectModel_AlreadyLoaded_ShortCircuitsWithLoadedEvent()
		{
			_state.IsReady = true; // a loaded model only short-circuits when the state is actually ready
			_state.LoadedModelPath = Path.Combine("some", "dir", "Qwen3-0.6B-Q8_0.gguf");

			var response = await _client.PostAsync("/v1/models/select", Json("""{"repo":"ggml-org/Qwen3-0.6B-GGUF","file":"Qwen3-0.6B-Q8_0.gguf"}"""), TestContext.Current.CancellationToken);
			response.EnsureSuccessStatusCode();

			var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
			body.Should().Contain("event: started");
			body.Should().Contain("event: loaded");
		}

		[Fact]
		public async Task SelectModel_DownloadFails_ReturnsErrorEvent()
		{
			var store = (FakeGgufModelStore)_app.Services.GetRequiredService<IGgufModelStore>();
			store.EnsureDownloadedException = new InvalidOperationException("simulated download failure");

			var response = await _client.PostAsync("/v1/models/select", Json("""{"repo":"ggml-org/Qwen3-0.6B-GGUF","file":"Qwen3-0.6B-Q8_0.gguf"}"""), TestContext.Current.CancellationToken);
			response.EnsureSuccessStatusCode();

			var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
			body.Should().Contain("event: started");
			body.Should().Contain("event: error");
		}

		[Fact]
		public async Task SelectModel_DownloadProgress_StreamsProgressEventsBeforeError()
		{
			var store = (FakeGgufModelStore)_app.Services.GetRequiredService<IGgufModelStore>();
			store.DownloadProgressReports = [(25, 100), (60, 100), (90, 100)];
			store.EnsureDownloadedException = new InvalidOperationException("connection lost mid-download");

			var response = await _client.PostAsync("/v1/models/select", Json("""{"repo":"ggml-org/Qwen3-0.6B-GGUF","file":"Qwen3-0.6B-Q8_0.gguf"}"""), TestContext.Current.CancellationToken);
			response.EnsureSuccessStatusCode();

			var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
			var startedIndex = body.IndexOf("event: started", StringComparison.Ordinal);
			var firstProgressIndex = body.IndexOf("\"phase\":\"download\"", StringComparison.Ordinal);
			var errorIndex = body.IndexOf("event: error", StringComparison.Ordinal);

			startedIndex.Should().BeGreaterThanOrEqualTo(0);
			firstProgressIndex.Should().BeGreaterThan(startedIndex, "progress frames are queued by the downloader and drained in order");
			errorIndex.Should().BeGreaterThan(firstProgressIndex, "buffered progress frames must be flushed before the error event");
			body.Should().Contain("\"percent\":25");
			body.Should().Contain("\"percent\":90");
		}

		private sealed class FakeGgufModelStore : IGgufModelStore
		{
			public Exception? EnsureDownloadedException { get; set; }

			public List<(long BytesDownloaded, long? TotalBytes)> DownloadProgressReports { get; set; } = [];

			public IReadOnlyList<LocalModel> ListLocalModels() => Array.Empty<LocalModel>();

			public async Task<string> EnsureDownloadedAsync(string repoId, string fileName, ILogger logger, IProgress<(long BytesDownloaded, long? TotalBytes)>? progress = null, CancellationToken cancellationToken = default)
			{
				foreach (var report in DownloadProgressReports)
				{
					progress?.Report(report);

					// Let the request thread drain concurrently, like a real download streaming bytes over time.
					await Task.Delay(5, cancellationToken);
				}

				if (EnsureDownloadedException is not null)
					throw EnsureDownloadedException;

				return Path.Combine("models", fileName);
			}
		}
	}
}
