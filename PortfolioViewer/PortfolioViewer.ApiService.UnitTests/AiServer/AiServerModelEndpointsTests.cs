using System.Net;
using System.Text;
using System.Text.Json;
using AwesomeAssertions;
using GhostfolioSidekick.PortfolioViewer.ApiService.AiServer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit.v3;

namespace GhostfolioSidekick.PortfolioViewer.ApiService.UnitTests.AiServer
{
	/// <summary>
	/// Tests for the model management endpoints and chat proxy (GET /v1/models/state, POST /v1/models/select, POST /v1/chat/completions).
	/// The external inference server (Ollama, llama-server, ...) is emulated with a fake HTTP handler: no real server is required.
	/// </summary>
	public class AiServerModelEndpointsTests : IAsyncLifetime, IAsyncDisposable
	{
		private WebApplication _app;
		private HttpClient _client;
		private FakeUpstreamHandler _upstream;

		public async ValueTask InitializeAsync()
		{
			var builder = WebApplication.CreateBuilder(new WebApplicationOptions { Args = Array.Empty<string>() });
			builder.Logging.ClearProviders();
			builder.WebHost.UseTestServer();

			_upstream = new FakeUpstreamHandler();
			builder.Services.AddHttpClient(AiServerProxy.ClientName, client => client.BaseAddress = new Uri("http://inference.test/"))
				.ConfigurePrimaryHttpMessageHandler(() => _upstream);

			_app = builder.Build();
			_app.MapAiServerChatProxy();
			_app.MapAiServerModelEndpoints();
			await _app.StartAsync(TestContext.Current.CancellationToken);
			_client = _app.GetTestClient();
		}

		public async ValueTask DisposeAsync()
		{
			_client.Dispose();
			await _app.DisposeAsync();
		}

		private static StringContent Json(string body) => new(body, Encoding.UTF8, new System.Net.Http.Headers.MediaTypeHeaderValue("application/json"));

		// ── GET /v1/models/state ────────────────────────────────────────────────

		[Fact]
		public async Task ModelsState_UpstreamReportsLoadedModel_ReturnsFileName()
		{
			_upstream.EnqueueJson("""{"data":[{"id":"Qwen3-4B-Q4_K_M.gguf"}]}""");

			var response = await _client.GetAsync("/v1/models/state", TestContext.Current.CancellationToken);
			response.StatusCode.Should().Be(HttpStatusCode.OK);

			using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
			doc.RootElement.GetProperty("loaded").GetString().Should().Be("Qwen3-4B-Q4_K_M.gguf");
			doc.RootElement.GetProperty("downloaded").GetArrayLength().Should().Be(0);
			doc.RootElement.GetProperty("available").EnumerateArray().Select(e => e.GetString()).Should().Equal("Qwen3-4B-Q4_K_M.gguf");
		}

		[Fact]
		public async Task ModelsState_UpstreamReportsMultipleModels_ReturnsAllAsAvailable()
		{
			// Ollama lists every pulled model at /v1/models; the first one doubles as the default.
			_upstream.EnqueueJson("""{"data":[{"id":"qwen3:8b"},{"id":"qwen2.5:3b"}]}""");

			var response = await _client.GetAsync("/v1/models/state", TestContext.Current.CancellationToken);
			response.StatusCode.Should().Be(HttpStatusCode.OK);

			using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
			doc.RootElement.GetProperty("loaded").GetString().Should().Be("qwen3:8b");
			doc.RootElement.GetProperty("available").EnumerateArray().Select(e => e.GetString()).Should().Equal("qwen3:8b", "qwen2.5:3b");
		}

		[Fact]
		public async Task ModelsState_UpstreamReportsPath_KeepsIdVerbatim()
		{
			// The id is sent back as `model` in completions, so it must survive the round-trip unchanged (e.g. Ollama hf.co paths).
			_upstream.EnqueueJson("""{"data":[{"id":"/models/Qwen3-0.6B-Q8_0.gguf"}]}""");

			var response = await _client.GetAsync("/v1/models/state", TestContext.Current.CancellationToken);
			response.StatusCode.Should().Be(HttpStatusCode.OK);

			using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
			doc.RootElement.GetProperty("loaded").GetString().Should().Be("/models/Qwen3-0.6B-Q8_0.gguf");
		}

		[Fact]
		public async Task ModelsState_NoModelLoaded_ReturnsNullLoaded()
		{
			_upstream.EnqueueJson("""{"data":[]}""");

			var response = await _client.GetAsync("/v1/models/state", TestContext.Current.CancellationToken);
			response.StatusCode.Should().Be(HttpStatusCode.OK);

			using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
			doc.RootElement.GetProperty("loaded").ValueKind.Should().Be(JsonValueKind.Null);
			doc.RootElement.GetProperty("available").GetArrayLength().Should().Be(0);
		}

		[Fact]
		public async Task ModelsState_UpstreamUnreachable_Returns503()
		{
			var response = await _client.GetAsync("/v1/models/state", TestContext.Current.CancellationToken);

			response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
		}

		[Fact]
		public async Task ModelsState_UpstreamReturnsInvalidJson_Returns503()
		{
			_upstream.EnqueueRaw("not json at all", "application/json");

			var response = await _client.GetAsync("/v1/models/state", TestContext.Current.CancellationToken);

			response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
		}

		[Fact]
		public async Task ModelsState_ProbeTimesOut_Returns503()
		{
			// Emulates a server that accepts the connection but never responds: the probe's own timeout must convert this into a clean "not ready" instead of hanging or erroring.
			_upstream.EnqueueCancellation();

			var response = await _client.GetAsync("/v1/models/state", TestContext.Current.CancellationToken);

			response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
		}

		// ── POST /v1/models/select ──────────────────────────────────────────────

		[Fact]
		public async Task Select_CatalogRequestWithLoadedModel_ReturnsLoadedEvent()
		{
			_upstream.EnqueueJson("""{"data":[{"id":"Qwen3-4B-Q4_K_M.gguf"}]}""");

			var response = await _client.PostAsync("/v1/models/select", Json("""{"repo":"ggml-org/Qwen3-4B-GGUF","file":"Qwen3-4B-Q4_K_M.gguf"}"""), TestContext.Current.CancellationToken);
			response.EnsureSuccessStatusCode();

			var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
			body.Should().Contain("event: started");
			body.Should().Contain("event: loaded");
		}

		[Fact]
		public async Task Select_NoModelLoaded_ReturnsErrorEventWithGuidance()
		{
			_upstream.EnqueueJson("""{"data":[]}""");

			var response = await _client.PostAsync("/v1/models/select", Json("""{"repo":"ggml-org/Qwen3-4B-GGUF","file":"Qwen3-4B-Q4_K_M.gguf"}"""), TestContext.Current.CancellationToken);
			response.EnsureSuccessStatusCode();

			var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
			body.Should().Contain("event: error");
			body.Should().Contain("--hf-repo ggml-org/Qwen3-4B-GGUF");
		}

		[Fact]
		public async Task Select_UpstreamUnreachable_ReturnsErrorEvent()
		{
			var response = await _client.PostAsync("/v1/models/select", Json("""{"repo":"ggml-org/Qwen3-4B-GGUF","file":"Qwen3-4B-Q4_K_M.gguf"}"""), TestContext.Current.CancellationToken);
			response.EnsureSuccessStatusCode();

			var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
			body.Should().Contain("event: error");
			body.Should().Contain("unreachable");
		}

		[Fact]
		public async Task Select_UpstreamReturnsInvalidJson_ReturnsErrorEvent()
		{
			_upstream.EnqueueRaw("not json at all", "application/json");

			var response = await _client.PostAsync("/v1/models/select", Json("""{"repo":"ggml-org/Qwen3-4B-GGUF","file":"Qwen3-4B-Q4_K_M.gguf"}"""), TestContext.Current.CancellationToken);
			response.EnsureSuccessStatusCode();

			var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
			body.Should().Contain("event: error");
			body.Should().Contain("invalid model state");
		}

		[Fact]
		public async Task Select_MissingFields_ReturnsBadRequest()
		{
			var response = await _client.PostAsync("/v1/models/select", Json("{}"), TestContext.Current.CancellationToken);

			response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
		}

		[Fact]
		public async Task Select_MalformedJsonBody_ReturnsBadRequest()
		{
			var response = await _client.PostAsync("/v1/models/select", Json("not json at all"), TestContext.Current.CancellationToken);

			response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
		}

		[Theory]
		[InlineData("ghostfolio-sidekick-ci/nonexistent-model-repo", "Qwen3-0.6B-Q8_0.gguf")] // unknown repo
		[InlineData("ggml-org/Qwen3-0.6B-GGUF", "../../evil.gguf")] // path traversal file
		[InlineData("ggml-org/Qwen3-0.6B-GGUF", "Qwen3-4B-Q4_K_M.gguf")] // file belongs to a different catalog option
		public async Task Select_NotInCatalog_ReturnsBadRequest(string repo, string file)
		{
			var response = await _client.PostAsync("/v1/models/select", Json(JsonSerializer.Serialize(new { repo, file })), TestContext.Current.CancellationToken);

			response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
			_upstream.Requests.Should().BeEmpty("catalog validation happens before the upstream is contacted");
		}

		// ── POST /v1/chat/completions (streaming passthrough) ───────────────────

		[Fact]
		public async Task ChatProxy_ForwardsRequestAndStreamsResponse()
		{
			const string sse = "event: message\ndata: {\"choices\":[{\"delta\":{\"content\":\"hi\"}}]}\n\ndata: [DONE]\n\n";
			_upstream.EnqueueRaw(sse, "text/event-stream");

			var response = await _client.PostAsync("/v1/chat/completions", Json("""{"messages":[{"role":"user","content":"hello"}],"stream":true}"""), TestContext.Current.CancellationToken);

			response.StatusCode.Should().Be(HttpStatusCode.OK);
			response.Content.Headers.ContentType!.MediaType.Should().Be("text/event-stream");

			var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
			body.Should().Contain("\"content\":\"hi\"");
			body.Should().Contain("[DONE]");

			var request = _upstream.Requests.Single();
			request.Method.Should().Be(HttpMethod.Post);
			request.Uri.Should().Be("http://inference.test/v1/chat/completions");
			request.Body.Should().Contain("\"role\":\"user\"").And.Contain("hello");
		}

		[Fact]
		public async Task ChatProxy_UpstreamUnreachable_Returns502()
		{
			var response = await _client.PostAsync("/v1/chat/completions", Json("""{"messages":[],"stream":true}"""), TestContext.Current.CancellationToken);

			response.StatusCode.Should().Be(HttpStatusCode.BadGateway);
		}

		[Fact]
		public async Task ChatProxy_UpstreamError_PassesStatusCodeThrough()
		{
			_upstream.EnqueueRaw("""{"error":{"message":"context length exceeded"}}""", "application/json", status: 400);

			var response = await _client.PostAsync("/v1/chat/completions", Json("""{"messages":[],"stream":true}"""), TestContext.Current.CancellationToken);

			response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
			(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).Should().Contain("context length exceeded");
		}

		private sealed record UpstreamRequest(HttpMethod Method, string Uri, string Body);

		private sealed class FakeUpstreamHandler : HttpMessageHandler
		{
			private readonly Queue<(string Body, string ContentType, int Status)> _responses = [];
			private bool _cancelNextRequest;

			public List<UpstreamRequest> Requests { get; } = [];

			public void EnqueueJson(string body) => Enqueue(body, "application/json");

			public void EnqueueRaw(string body, string contentType, int status = 200) => Enqueue(body, contentType, status);

			/// <summary>Fails the next request with an OperationCanceledException, emulating a probe timeout without waiting for the real one.</summary>
			public void EnqueueCancellation() => _cancelNextRequest = true;

			private void Enqueue(string body, string contentType, int status = 200) => _responses.Enqueue((body, contentType, status));

			protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
			{
				var recordedBody = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
				Requests.Add(new UpstreamRequest(request.Method, request.RequestUri?.ToString() ?? "", recordedBody));

				if (_cancelNextRequest)
				{
					_cancelNextRequest = false;
					throw new TaskCanceledException("upstream did not respond in time");
				}

				if (_responses.Count == 0)
					throw new HttpRequestException("no upstream response queued");

				var (body, contentType, status) = _responses.Dequeue();
				return new HttpResponseMessage((HttpStatusCode)status) { Content = new StringContent(body, Encoding.UTF8, contentType) };
			}
		}
	}
}