using System.Net;
using System.Net.Http.Headers;
using AwesomeAssertions;
using GhostfolioSidekick.Configuration;
using GhostfolioSidekick.Model;
using GhostfolioSidekick.PortfolioViewer.ApiService.Auth;
using GhostfolioSidekick.PortfolioViewer.ApiService.Controllers;
using GhostfolioSidekick.PortfolioViewer.WASM.Data.Models;
using GhostfolioSidekick.PortfolioViewer.WASM.Data.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit.v3;

namespace GhostfolioSidekick.PortfolioViewer.ApiService.UnitTests.Auth
{
	/// <summary>
	/// Tests for the /api/data bearer-token guard: unit-level predicate/comparison behaviour plus the
	/// pipeline-level contract that an unauthenticated /api/data/* request gets 401 and can NEVER fall
	/// through to the SPA fallback (index.html + 200). The guard is unconditional — no AI-inference
	/// configuration is involved here, mirroring Program.cs.
	/// </summary>
	public class DataApiAuthTests : IAsyncLifetime, IAsyncDisposable
	{
		private const string Token = "test-access-token";

		private WebApplication _app = null!;
		private HttpClient _client = null!;

		public async ValueTask InitializeAsync()
		{
			var builder = WebApplication.CreateBuilder(new WebApplicationOptions { Args = [] });
			builder.Logging.ClearProviders();
			builder.WebHost.UseTestServer();

			var applicationSettings = new Mock<IApplicationSettings>();
			_ = applicationSettings.Setup(x => x.GhostfolioAccessToken).Returns(Token);
			builder.Services.AddSingleton(applicationSettings.Object);

			// Mocked data services so no database is required.
			var holdingsDataService = new Mock<IHoldingsDataService>();
			_ = holdingsDataService.Setup(x => x.GetHoldingsAsync(It.IsAny<CancellationToken>()))
				.ReturnsAsync([new HoldingDisplayModel
				{
					Name = "Apple",
					Symbols = ["AAPL"],
					CurrentValue = Money.Zero(Currency.EUR),
					AveragePrice = Money.Zero(Currency.EUR),
					CurrentPrice = Money.Zero(Currency.EUR),
					GainLoss = Money.Zero(Currency.EUR),
				}]);
			builder.Services.AddSingleton(holdingsDataService.Object);
			builder.Services.AddSingleton(Mock.Of<IAccountDataService>());
			builder.Services.AddSingleton(Mock.Of<IDividendsService>());
			builder.Services.AddSingleton(Mock.Of<ITransactionService>());
			builder.Services.AddSingleton(Mock.Of<IPriceTargetsService>());
			builder.Services.AddSingleton(Mock.Of<IDataIssuesService>());
			builder.Services.AddControllers().AddApplicationPart(typeof(HealthController).Assembly);

			_app = builder.Build();

			// Mirror Program.cs ordering: UseRouting first, then the guard, then controllers, then the
			// SPA fallback. The fallback must be a ROUTING-LEVEL fallback (MapFallback), not a terminal
			// app.Run() handler — a terminal handler bypasses endpoint routing and would intercept even
			// matched /api/data endpoints (empirically verified). The guard runs before UseEndpoints, so an
			// unauthenticated /api/data/* request gets 401 and can never reach the fallback.
			_app.UseRouting();
			var settings = _app.Services.GetRequiredService<IApplicationSettings>();
			_app.Use(async (context, next) =>
			{
				if (DataApiAuth.Protects(context.Request) && !DataApiAuth.IsAuthorized(context.Request, settings.GhostfolioAccessToken))
				{
					context.Response.StatusCode = StatusCodes.Status401Unauthorized;
					return;
				}

				await next();
			});
			_app.MapControllers();

			// Stand-in for UseStaticFiles + MapFallbackToFile("index.html"): anything reaching this
			// point would be the SPA shell answered with 200 — exactly what the guard must prevent.
			_app.MapFallback(async context =>
			{
				context.Response.ContentType = "text/html";
				await context.Response.WriteAsync("<!DOCTYPE html><html><body>SPA fallback</body></html>");
			});

			await _app.StartAsync(TestContext.Current.CancellationToken);
			_client = _app.GetTestClient();
		}

		public async ValueTask DisposeAsync()
		{
			_client.Dispose();
			await _app.DisposeAsync();
		}

		private static HttpRequest CreateRequest(string path, string? authorization = null)
		{
			var context = new DefaultHttpContext();
			context.Request.Path = path;
			if (authorization is not null)
				context.Request.Headers.Authorization = authorization;

			return context.Request;
		}

		// ── Predicate / comparison unit tests ─────────────────────────────────────────────────

		[Theory]
		[InlineData("/api/data")]
		[InlineData("/api/data/health")]
		[InlineData("/api/data/holdings")]
		[InlineData("/API/DATA/accounts")] // route matching is case-insensitive
		public void Protects_DataApiPaths_ReturnsTrue(string path) => DataApiAuth.Protects(CreateRequest(path)).Should().BeTrue();

		[Theory]
		[InlineData("/")]
		[InlineData("/v1/models/state")] // the /v1 surface is AiServerAuth's job, not this guard's
		[InlineData("/api/datax")] // segment boundary, not the /api/data prefix
		[InlineData("/api/version")]
		public void Protects_OtherPaths_ReturnsFalse(string path) => DataApiAuth.Protects(CreateRequest(path)).Should().BeFalse();

		[Fact]
		public void IsAuthorized_NoTokenConfigured_ReturnsFalse()
			=> DataApiAuth.IsAuthorized(CreateRequest("/api/data/health", "Bearer anything"), "").Should().BeFalse();

		[Fact]
		public void IsAuthorized_WrongToken_ReturnsFalse()
			=> DataApiAuth.IsAuthorized(CreateRequest("/api/data/health", "Bearer wrong-token"), Token).Should().BeFalse();

		[Fact]
		public void IsAuthorized_CorrectToken_ReturnsTrue()
			=> DataApiAuth.IsAuthorized(CreateRequest("/api/data/health", $"Bearer {Token}"), Token).Should().BeTrue();

		// ── Pipeline-level tests ──────────────────────────────────────────────────────────────

		[Fact]
		public async Task DataApi_NoToken_Returns401_AndNotTheSpaFallback()
		{
			var response = await _client.GetAsync("/api/data/health", TestContext.Current.CancellationToken);

			response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
			var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
			body.Should().NotContain("SPA fallback");
			response.Content.Headers.ContentType?.MediaType.Should().NotBe("text/html");
		}

		[Fact]
		public async Task DataApi_UnknownSubpath_NoToken_Returns401_NeverFallsThroughToFallback()
		{
			// Even a path with no matching controller must NOT reach the fallback — that is the
			// regression this guard exists to prevent (index.html + 200 to an API client).
			var response = await _client.GetAsync("/api/data/definitely-not-a-route", TestContext.Current.CancellationToken);

			response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
			var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
			body.Should().NotContain("SPA fallback");
		}

		[Fact]
		public async Task DataApi_WrongToken_Returns401()
		{
			var request = new HttpRequestMessage(HttpMethod.Get, "/api/data/health");
			request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "wrong-token");

			var response = await _client.SendAsync(request, TestContext.Current.CancellationToken);

			response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
		}

		[Fact]
		public async Task DataApi_WithToken_Returns200()
		{
			var request = new HttpRequestMessage(HttpMethod.Get, "/api/data/health");
			request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Token);

			var response = await _client.SendAsync(request, TestContext.Current.CancellationToken);

			response.StatusCode.Should().Be(HttpStatusCode.OK);
		}

		[Fact]
		public async Task DataApi_HoldingsWithToken_Returns200WithJson()
		{
			var request = new HttpRequestMessage(HttpMethod.Get, "/api/data/holdings");
			request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Token);

			var response = await _client.SendAsync(request, TestContext.Current.CancellationToken);

			response.StatusCode.Should().Be(HttpStatusCode.OK);
			response.Content.Headers.ContentType?.MediaType.Should().Be("application/json");
			var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
			body.Should().Contain("Apple");
		}

		[Fact]
		public async Task NonDataApiPath_IsNotGuarded_AndReachesTheSpaFallback()
		{
			// The guard is path-scoped: everything outside /api/data keeps the normal SPA behaviour.
			var response = await _client.GetAsync("/", TestContext.Current.CancellationToken);

			response.StatusCode.Should().Be(HttpStatusCode.OK);
			var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
			body.Should().Contain("SPA fallback");
		}
	}
}