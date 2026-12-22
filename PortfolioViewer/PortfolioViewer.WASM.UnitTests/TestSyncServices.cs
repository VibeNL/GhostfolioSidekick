using GhostfolioSidekick.PortfolioViewer.WASM.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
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

			var syncState = new SyncStateService(tracking.Object);

			// The tracking mock completes synchronously, so this cannot deadlock or block.
			syncState.InitializeAsync().GetAwaiter().GetResult();

			services.AddSingleton(syncState);
			services.AddSingleton(_ => new SyncOrchestrator(
				syncState,
				Mock.Of<IWakeLockService>(),
				tracking.Object,
				Mock.Of<IServiceScopeFactory>(),
				Mock.Of<ILogger<SyncOrchestrator>>()));
		}
	}
}