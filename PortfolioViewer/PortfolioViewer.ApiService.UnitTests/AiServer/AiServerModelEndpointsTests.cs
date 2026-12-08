using AwesomeAssertions;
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
	/// A bare dotLLM ServerState is hosted on TestServer: no model is ever loaded in these tests.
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
		public async Task SelectModel_AlreadyLoaded_ShortCircuitsWithLoadedEvent()
		{
			_state.LoadedModelPath = Path.Combine("some", "dir", "Qwen3-0.6B-Q4_0.gguf");

			var response = await _client.PostAsync("/v1/models/select", Json("""{"repo":"ggml-org/Qwen3-GGUF","file":"Qwen3-0.6B-Q4_0.gguf"}"""), TestContext.Current.CancellationToken);
			response.EnsureSuccessStatusCode();

			var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
			body.Should().Contain("event: started");
			body.Should().Contain("event: loaded");
		}

		[Fact]
		public async Task SelectModel_DownloadFails_ReturnsErrorEvent()
		{
			var repo = "ghostfolio-sidekick-ci/nonexistent-model-repo";
			var file = $"test-{Guid.NewGuid():N}.gguf";
			var json = JsonSerializer.Serialize(new { repo, file });
			var response = await _client.PostAsync("/v1/models/select", Json(json), TestContext.Current.CancellationToken);
			response.EnsureSuccessStatusCode();

			var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
			body.Should().Contain("event: started");
			body.Should().Contain("event: error");
		}
	}
}
