using AwesomeAssertions;
using GhostfolioSidekick.PortfolioViewer.WASM.Clients;
using GhostfolioSidekick.PortfolioViewer.WASM.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Moq;

namespace GhostfolioSidekick.PortfolioViewer.WASM.UnitTests.Services
{
	public class SyncOrchestratorTests
	{
		private static SyncOrchestrator CreateOrchestrator(
			SyncStateService syncStateService,
			ISyncClient syncClient,
			IWakeLockService? wakeLockService = null,
			ISyncTrackingService? syncTrackingService = null)
		{
			var serviceProvider = new Mock<IServiceProvider>();
			serviceProvider.Setup(p => p.GetService(typeof(ISyncClient))).Returns(syncClient);

			var scope = new Mock<IServiceScope>();
			scope.Setup(s => s.ServiceProvider).Returns(serviceProvider.Object);

			var scopeFactory = new Mock<IServiceScopeFactory>();
			scopeFactory.Setup(f => f.CreateScope()).Returns(scope.Object);

			return new SyncOrchestrator(
				syncStateService,
				wakeLockService ?? new Mock<IWakeLockService>().Object,
				syncTrackingService ?? new Mock<ISyncTrackingService>().Object,
				scopeFactory.Object,
				Mock.Of<ILogger<SyncOrchestrator>>());
		}

		private static Mock<ISyncClient> CompletingClient()
		{
			var client = new Mock<ISyncClient>();
			client
				.Setup(c => c.SyncPortfolio(It.IsAny<IProgress<(string action, int progress)>>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
				.Returns(Task.CompletedTask);
			return client;
		}

		[Fact]
		public async Task StartSyncAsync_OnSuccess_PersistsLastSyncTime_AndCompletes()
		{
			var syncState = new SyncStateService(new Mock<ISyncTrackingService>().Object);
			var tracking = new Mock<ISyncTrackingService>();
			var client = CompletingClient();
			var orchestrator = CreateOrchestrator(syncState, client.Object, syncTrackingService: tracking.Object);

			await orchestrator.StartSyncAsync();

			syncState.Phase.Should().Be(SyncPhase.Completed);
			syncState.IsSyncing.Should().BeFalse();
			syncState.LocalDataReady.Should().BeTrue();
			syncState.LastSyncCompletedAt.Should().NotBeNull();
			syncState.ProgressPercent.Should().Be(100);
			tracking.Verify(t => t.SetLastSyncTimeAsync(It.IsAny<DateTime>()), Times.Once);
			client.Verify(c => c.SyncPortfolio(It.IsAny<IProgress<(string action, int progress)>>(), false, It.IsAny<CancellationToken>()), Times.Once);
		}

		[Fact]
		public async Task StartSyncAsync_ForwardsForceFullSync_ToClient()
		{
			var syncState = new SyncStateService(new Mock<ISyncTrackingService>().Object);
			var client = CompletingClient();
			var orchestrator = CreateOrchestrator(syncState, client.Object);

			await orchestrator.StartSyncAsync(forceFullSync: true);

			client.Verify(c => c.SyncPortfolio(It.IsAny<IProgress<(string action, int progress)>>(), true, It.IsAny<CancellationToken>()), Times.Once);
		}

		[Fact]
		public async Task StartSyncAsync_OnFailure_InvalidatesReadiness_AndClearsPersistedMarker()
		{
			var tracking = new Mock<ISyncTrackingService>();
			tracking.Setup(t => t.GetLastSyncTimeAsync()).ReturnsAsync(new DateTime(2026, 12, 1));
			var syncState = new SyncStateService(tracking.Object);
			await syncState.InitializeAsync();
			syncState.LocalDataReady.Should().BeTrue();

			var client = new Mock<ISyncClient>();
			client
				.Setup(c => c.SyncPortfolio(It.IsAny<IProgress<(string action, int progress)>>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
				.Returns(Task.FromException(new InvalidOperationException("sync exploded")));
			var orchestrator = CreateOrchestrator(syncState, client.Object, syncTrackingService: tracking.Object);

			await orchestrator.StartSyncAsync();

			syncState.Phase.Should().Be(SyncPhase.Failed);
			syncState.IsSyncing.Should().BeFalse();
			syncState.LastError.Should().Be("sync exploded");
			syncState.LocalDataReady.Should().BeFalse("a failed run may leave an empty or partial database behind");
			tracking.Verify(t => t.SetLastSyncTimeAsync(It.IsAny<DateTime>()), Times.Never);
			tracking.Verify(t => t.ClearSyncTimeAsync(), Times.Once,
				"the persisted marker must be removed so a restart cannot advertise readiness");
		}

		[Fact]
		public async Task StartSyncAsync_WhenMarkerClearFails_StillMarksFailed()
		{
			var tracking = new Mock<ISyncTrackingService>();
			tracking.Setup(t => t.ClearSyncTimeAsync()).ThrowsAsync(new InvalidOperationException("storage offline"));
			var syncState = new SyncStateService(tracking.Object);
			var client = new Mock<ISyncClient>();
			client
				.Setup(c => c.SyncPortfolio(It.IsAny<IProgress<(string action, int progress)>>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
				.Returns(Task.FromException(new InvalidOperationException("sync exploded")));
			var orchestrator = CreateOrchestrator(syncState, client.Object, syncTrackingService: tracking.Object);

			await orchestrator.StartSyncAsync();

			syncState.Phase.Should().Be(SyncPhase.Failed);
			syncState.LastError.Should().Be("sync exploded");
			syncState.LocalDataReady.Should().BeFalse();
		}

		[Fact]
		public async Task StartSyncAsync_OnSuccess_RestoresReadiness_InvalidatedByTheDestructivePhase()
		{
			var tracking = new Mock<ISyncTrackingService>();
			tracking.Setup(t => t.GetLastSyncTimeAsync()).ReturnsAsync(new DateTime(2026, 12, 1));
			var syncState = new SyncStateService(tracking.Object);
			await syncState.InitializeAsync();

			var orchestrator = CreateOrchestrator(syncState, CompletingClient().Object, syncTrackingService: tracking.Object);

			await orchestrator.StartSyncAsync();

			syncState.LocalDataReady.Should().BeTrue("readiness is restored after the marker was re-persisted");
			syncState.LastSyncCompletedAt.Should().NotBeNull();
			tracking.Verify(t => t.SetLastSyncTimeAsync(It.IsAny<DateTime>()), Times.Once);
			tracking.Verify(t => t.ClearSyncTimeAsync(), Times.Never, "a successful run keeps the persisted marker");
		}

		[Fact]
		public async Task StartSyncAsync_WhenAlreadyRunning_IsSingleFlight()
		{
			var syncState = new SyncStateService(new Mock<ISyncTrackingService>().Object);
			var client = new Mock<ISyncClient>();
			var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
			client
				.Setup(c => c.SyncPortfolio(It.IsAny<IProgress<(string action, int progress)>>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
				.Returns(() => gate.Task);
			var orchestrator = CreateOrchestrator(syncState, client.Object);

			var first = orchestrator.StartSyncAsync();

			// The first run is suspended inside the client; a second request must be a no-op.
			var second = orchestrator.StartSyncAsync();

			gate.SetResult();
			await Task.WhenAll(first, second);

			client.Verify(
				c => c.SyncPortfolio(It.IsAny<IProgress<(string action, int progress)>>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()),
				Times.Once,
				"a concurrent sync request must not start a second sync run");
			syncState.Phase.Should().Be(SyncPhase.Completed);
		}

		[Fact]
		public async Task StartSyncAsync_ReleasesWakeLock_AndClearsWakeLockState()
		{
			var syncState = new SyncStateService(new Mock<ISyncTrackingService>().Object);
			var wakeLock = new Mock<IWakeLockService>();
			wakeLock.Setup(w => w.RequestWakeLockAsync()).ReturnsAsync(true);
			var client = CompletingClient();
			var orchestrator = CreateOrchestrator(syncState, client.Object, wakeLockService: wakeLock.Object);

			await orchestrator.StartSyncAsync();

			wakeLock.Verify(w => w.ReleaseWakeLockAsync(), Times.Once);
			syncState.ScreenWakeLockActive.Should().BeFalse();
		}

		[Fact]
		public async Task NotifyDataDeletedAsync_ResetsState_AndClearsLastSyncMarker()
		{
			var syncState = new SyncStateService(new Mock<ISyncTrackingService>().Object);
			var tracking = new Mock<ISyncTrackingService>();
			var orchestrator = CreateOrchestrator(syncState, CompletingClient().Object, syncTrackingService: tracking.Object);

			syncState.StartSync("Starting sync...");
			syncState.Complete(DateTime.Now);

			await orchestrator.NotifyDataDeletedAsync();

			syncState.Phase.Should().Be(SyncPhase.Idle);
			syncState.LocalDataReady.Should().BeFalse();
			tracking.Verify(t => t.ClearSyncTimeAsync(), Times.Once);
		}
	}
}