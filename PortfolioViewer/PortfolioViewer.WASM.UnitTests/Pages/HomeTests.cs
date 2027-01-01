using AwesomeAssertions;
using Bunit;
using GhostfolioSidekick.Database;
using GhostfolioSidekick.Database.Repository;
using GhostfolioSidekick.PortfolioViewer.WASM.Clients;
using GhostfolioSidekick.PortfolioViewer.WASM.Data.Services;
using GhostfolioSidekick.PortfolioViewer.WASM.Pages;
using GhostfolioSidekick.PortfolioViewer.WASM.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;
using Microsoft.JSInterop.Infrastructure;
using Moq;
using System.Net;

namespace GhostfolioSidekick.PortfolioViewer.WASM.UnitTests.Pages
{
	/// <summary>
	/// Tests for Home's ungated sync UX (Home hosts the sync UI and is deliberately NOT wrapped in
	/// DataReadinessGuard): dashboard KPI reads must be suppressed while a sync rewrites the local
	/// database and refreshed when the run finishes, and LocalDataReady transitions in both directions
	/// must force the app-wide reload (forceBlazorReload) so the sticky DataScopeSelector re-decides
	/// Local vs Server instead of pinning every decorated service to the stale source.
	/// </summary>
	public class HomeTests : BunitContext
	{
		private readonly Mock<ISyncTrackingService> _tracking;
		private readonly SyncStateService _syncState;
		private readonly Mock<IJSRuntime> _jsRuntime;
		private readonly Mock<IHoldingsDataService> _holdings;

		public HomeTests()
		{
			_tracking = new Mock<ISyncTrackingService>();
			_tracking.Setup(t => t.GetLastSyncTimeAsync()).ReturnsAsync((DateTime?)null);
			var probe = new Mock<ILocalDataReadinessProbe>();
			probe.Setup(p => p.HasSyncedDataAsync(It.IsAny<CancellationToken>())).ReturnsAsync(true);
			_syncState = new SyncStateService(_tracking.Object, probe.Object);

			_jsRuntime = new Mock<IJSRuntime>();

			_holdings = new Mock<IHoldingsDataService>();
			_holdings.Setup(h => h.GetHoldingsAsync(It.IsAny<CancellationToken>())).ReturnsAsync([]);

			var dividends = new Mock<IDividendsService>();
			dividends.Setup(d => d.GetDividendsAsync(It.IsAny<DateOnly?>(), It.IsAny<DateOnly?>())).ReturnsAsync([]);

			Services.AddSingleton(_syncState);
			Services.AddSingleton(_jsRuntime.Object);
			Services.AddSingleton(Mock.Of<IVersionService>());
			Services.AddSingleton(_holdings.Object);
			Services.AddSingleton(dividends.Object);

			// Migration status probe: fail fast so OnInitializedAsync's try/catch keeps MigrationStatus null.
			Services.AddSingleton(new HttpClient(new NotFoundHandler()));

			// Home injects the concrete PortfolioClient for delete-all-data; the transition tests never
			// invoke it, so an unstubbed proxy is enough (Moq bypasses the real constructor body).
			Services.AddSingleton(new Mock<PortfolioClient>(
				new HttpClient(new NotFoundHandler()),
				new Mock<SqlitePersistence>(Mock.Of<IJSRuntime>()).Object,
				new Mock<ICurrencyExchange>().Object,
				new Mock<IDbContextFactory<DatabaseContext>>().Object,
				_tracking.Object,
				TestSyncServices.DecliningDatabaseTransfer(),
				new Mock<ILogger<PortfolioClient>>().Object).Object);

			Services.AddSingleton<IPrivacyModeService, PrivacyModeService>();
			Services.AddSingleton(_ => new SyncOrchestrator(
				_syncState,
				Mock.Of<IWakeLockService>(),
				_tracking.Object,
				Mock.Of<IServiceScopeFactory>(),
				Mock.Of<ITaxReportCacheService>(),
				Mock.Of<ILogger<SyncOrchestrator>>()));

			// Home shares the readiness-transition reload invariant through the same service the
			// DataReadinessGuard uses; it subscribes to _syncState on construction, before Home mounts.
			Services.AddSingleton(_ => new ScopeTransitionReloader(
				_syncState,
				_jsRuntime.Object,
				Mock.Of<ILogger<ScopeTransitionReloader>>()));
		}

		[Fact]
		public void DashboardReads_ShouldBeSuppressed_WhileSyncing_AndRefreshedOnCompletion()
		{
			// A sync is already rewriting the local tables when Home mounts: the KPI load must not
			// observe a cleared or partially repopulated database.
			_syncState.StartSync("Starting sync...");

			var cut = Render<Home>();

			_holdings.Verify(h => h.GetHoldingsAsync(It.IsAny<CancellationToken>()), Times.Never,
				"dashboard reads must be suppressed while the tables are being rewritten");

			// The sync controls stay available during the run (Home is not gated).
			cut.Markup.Should().Contain("Syncing...");

			// When the run finishes, the dashboard refreshes against the now-settled database.
			_syncState.Complete(DateTime.UtcNow);

			cut.WaitForAssertion(() => _holdings.Verify(h => h.GetHoldingsAsync(It.IsAny<CancellationToken>()), Times.Once,
				"the dashboard must refresh once the run finished"));
		}

		[Fact]
		public void SyncCompleted_WhenMountedWithoutLocalData_ShouldForceReload_ForScopeReDecision()
		{
			// Home booted without local data: the sticky DataScopeSelector pinned Server. After the
			// sync completes, the app must reload so the scope re-decides Local — otherwise pages keep
			// serving HTTP data and fail offline despite LocalDataReady=true.
			var cut = Render<Home>();

			_syncState.StartSync("Starting sync...");
			_syncState.Complete(DateTime.UtcNow);

			cut.WaitForAssertion(() =>
			{
				_jsRuntime.Verify(js => js.InvokeAsync<IJSVoidResult>("forceBlazorReload", It.IsAny<object?[]?>()), Times.Once,
					"a readiness transition to ready must force the app-wide reload so the scope re-decides");
			});
		}

		[Fact]
		public async Task SyncCompleted_WhenMountedWithLocalData_ShouldRefreshDashboard_ButNotReload()
		{
			_tracking.Setup(t => t.GetLastSyncTimeAsync()).ReturnsAsync(new DateTime(2026, 1, 1));
			await _syncState.InitializeAsync();

			var cut = Render<Home>();

			// A re-sync of already-ready data keeps the Local scope valid: refresh the KPIs, no reload.
			_syncState.StartSync("Starting sync...");
			_syncState.Complete(DateTime.UtcNow);

			cut.WaitForAssertion(() => _holdings.Verify(h => h.GetHoldingsAsync(It.IsAny<CancellationToken>()), Times.Exactly(2),
				"once on mount and once when the run finished"));
			_jsRuntime.Verify(js => js.InvokeAsync<IJSVoidResult>("forceBlazorReload", It.IsAny<object?[]?>()), Times.Never,
				"no readiness transition occurred: the scope decision is still valid");
		}

		[Fact]
		public async Task DataDeleted_WhenMountedWithLocalData_ShouldForceReload_ForScopeReDecision()
		{
			_tracking.Setup(t => t.GetLastSyncTimeAsync()).ReturnsAsync(new DateTime(2026, 1, 1));
			await _syncState.InitializeAsync();

			var cut = Render<Home>();

			// Local data deleted: the sticky selector would stay pinned to the now-empty local
			// database, so the app must reload to re-decide (Server when reachable, gate otherwise).
			_syncState.ResetAfterDataDeleted();

			cut.WaitForAssertion(() =>
			{
				_jsRuntime.Verify(js => js.InvokeAsync<IJSVoidResult>("forceBlazorReload", It.IsAny<object?[]?>()), Times.Once,
					"losing local data must force the app-wide reload so the scope stops pinning Local");
			});
		}

		private sealed class NotFoundHandler : HttpMessageHandler
		{
			protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
			{
				return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
			}
		}
	}
}