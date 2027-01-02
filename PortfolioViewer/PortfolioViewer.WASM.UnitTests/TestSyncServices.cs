using GhostfolioSidekick.PortfolioViewer.WASM.Data.Services;
using GhostfolioSidekick.PortfolioViewer.WASM.Services;
using GhostfolioSidekick.PortfolioViewer.WASM.Services.ServerData;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;
using Moq;

namespace GhostfolioSidekick.PortfolioViewer.WASM.UnitTests
{
	/// <summary>
	/// Registers a "local data ready" SyncStateService + SyncOrchestrator into a bunit service
	/// collection so pages wrapped with <c>DataReadinessGuard</c> render their child content
	/// instead of the not-synced gate.
	/// </summary>
	internal static class TestSyncServices
	{
		public static void AddSyncServicesWithReadyData(this IServiceCollection services)
		{
			var tracking = new Mock<ISyncTrackingService>();
			tracking.Setup(t => t.GetLastSyncTimeAsync()).ReturnsAsync(new DateTime(2026, 1, 1));

			var probe = new Mock<ILocalDataReadinessProbe>();
			probe.Setup(p => p.HasSyncedDataAsync(It.IsAny<CancellationToken>())).ReturnsAsync(true);

			var syncState = new SyncStateService(tracking.Object, probe.Object);

			// The tracking mock completes synchronously, so this cannot deadlock or block.
			syncState.InitializeAsync().GetAwaiter().GetResult();

			services.AddSingleton(syncState);

			// DataReadinessGuard injects the availability probe unconditionally; with ready local data
			// it is never invoked, so an unreachable default is harmless.
			services.AddSingleton(Mock.Of<IServerDataAvailabilityProbe>());

			services.AddSingleton(_ => new SyncOrchestrator(
				syncState,
				Mock.Of<IWakeLockService>(),
				tracking.Object,
				Mock.Of<IServiceScopeFactory>(),
				Mock.Of<ITaxReportCacheService>(),
				Mock.Of<ILogger<SyncOrchestrator>>()));

			// DataReadinessGuard injects the shared transition reloader unconditionally; with ready
			// data no transition occurs, but the service must resolve for the guard to mount.
			services.AddSingleton(sp => new ScopeTransitionReloader(
				syncState,
				sp.GetRequiredService<IJSRuntime>(),
				Mock.Of<ILogger<ScopeTransitionReloader>>()));
		}

		/// <summary>
		/// A snapshot-transfer stub that always declines, so tests exercising the gRPC row-sync path
		/// directly can never be short-circuited by the database-transfer fast path.
		/// </summary>
		public static IDatabaseTransferService DecliningDatabaseTransfer()
		{
			var transfer = new Mock<IDatabaseTransferService>();
			transfer
				.Setup(t => t.TryTransferDatabaseAsync(It.IsAny<IProgress<(string action, int progress)>>(), It.IsAny<CancellationToken>()))
				.ReturnsAsync(false);
			return transfer.Object;
		}
	}
}