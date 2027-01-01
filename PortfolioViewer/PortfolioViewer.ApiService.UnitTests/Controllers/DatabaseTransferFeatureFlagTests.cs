using System.Net;
using System.Net.Http.Headers;
using AwesomeAssertions;
using GhostfolioSidekick.Configuration;
using GhostfolioSidekick.Database;
using GhostfolioSidekick.PortfolioViewer.ApiService.Auth;
using GhostfolioSidekick.PortfolioViewer.ApiService.Controllers;
using GhostfolioSidekick.PortfolioViewer.ApiService.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit.v3;

namespace GhostfolioSidekick.PortfolioViewer.ApiService.UnitTests.Controllers;

/// <summary>
/// Pipeline-level test for the whole-database transfer feature flag
/// (Features:DatabaseTransfer:Enabled=false → 503 decline). Mirrors the DatabaseTransferControllerTests
/// pattern: real TestServer pipeline with the same auth guard Program.cs ships, real controllers, and a
/// real seeded SQLite file — the decline must come from the flag, not from a missing database, so the
/// test proves the ops kill switch behaves like any other decline (non-success status the WASM client
/// handles by falling back to row-based sync).
/// </summary>
public class DatabaseTransferFeatureFlagTests : IAsyncLifetime, IAsyncDisposable
{
	private const string Token = "test-access-token";

	private WebApplication _app = null!;
	private HttpClient _client = null!;
	private string _databasePath = null!;

	public async ValueTask InitializeAsync()
	{
		// Seed a real SQLite database file so the ONLY reason for a decline is the disabled flag.
		_databasePath = Path.Combine(Path.GetTempPath(), $"apitest_flag_db_{Guid.NewGuid():N}.db");
		var options = new DbContextOptionsBuilder<DatabaseContext>()
			.UseSqlite($"Data Source={_databasePath}")
			.Options;
		using (var context = new DatabaseContext(options))
		{
			await context.Database.EnsureCreatedAsync(TestContext.Current.CancellationToken);
		}

		var builder = WebApplication.CreateBuilder(new WebApplicationOptions { Args = [] });
		builder.Logging.ClearProviders();
		builder.WebHost.UseTestServer();

		// The kill switch under test: explicitly disabled.
		builder.Configuration[DatabaseTransferController.EnabledFeatureKey] = "false";

		var applicationSettings = new Mock<IApplicationSettings>();
		_ = applicationSettings.Setup(x => x.GhostfolioAccessToken).Returns(Token);
		builder.Services.AddSingleton(applicationSettings.Object);

		var configurationHelper = new Mock<IConfigurationHelper>();
		_ = configurationHelper.Setup(x => x.GetConnectionStringBackup()).Returns(_databasePath);
		builder.Services.AddSingleton(configurationHelper.Object);

		builder.Services.AddControllers().AddApplicationPart(typeof(DatabaseTransferController).Assembly);

		_app = builder.Build();

		// Ordering mirrors Program.cs: routing, the SAME guard extension, then controllers.
		_app.UseRouting();
		_app.UseDataApiAuthGuard();
		_app.MapControllers();

		await _app.StartAsync(TestContext.Current.CancellationToken);
		_client = _app.GetTestClient();
	}

	public async ValueTask DisposeAsync()
	{
		_client.Dispose();
		await _app.DisposeAsync();

		try
		{
			File.Delete(_databasePath);
		}
		catch
		{
			// Ignore — best-effort cleanup of the temp seed file.
		}
	}

	[Fact]
	public async Task DatabaseEndpoint_WhenFeatureDisabled_Returns503_EvenThoughDatabaseExists()
	{
		var request = new HttpRequestMessage(HttpMethod.Get, "/api/data/database");
		request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Token);

		var response = await _client.SendAsync(request, TestContext.Current.CancellationToken);

		response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable,
			"the flag-off decline must be a non-success status the WASM client handles by falling back to row-based sync");

		response.Content.Headers.ContentType?.MediaType.Should().NotBe("application/octet-stream",
			"no database snapshot may be served while the feature is disabled");
	}
}