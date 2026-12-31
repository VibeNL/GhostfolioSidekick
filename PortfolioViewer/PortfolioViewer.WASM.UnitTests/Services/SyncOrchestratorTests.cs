using AwesomeAssertions;
using GhostfolioSidekick.PortfolioViewer.WASM.Clients;
using GhostfolioSidekick.PortfolioViewer.WASM.Data.Services;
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
			ISyncTrackingService? syncTrackingService = null,
			ITaxReportCacheService? taxReportCacheService = null)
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
				taxReportCacheService ?? new Mock<ITaxReportCacheService>().Object,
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
			var syncState = new SyncStateService(new Mock<ISyncTrackingService>().Object, Mock.Of<ILocalDataReadinessProbe>());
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
		public async Task StartSyncAsync_OnSuccess_InvalidatesTaxReportCache()
		{
			// A sync rewrites activities/holdings, so the day-scoped tax-report cache must be dropped —
			// otherwise the TaxReport page serves a pre-sync report for the rest of the calendar day.
			var syncState = new SyncStateService(new Mock<ISyncTrackingService>().Object, Mock.Of<ILocalDataReadinessProbe>());
			var taxCache = new Mock<ITaxReportCacheService>();
			var orchestrator = CreateOrchestrator(syncState, CompletingClient().Object, taxReportCacheService: taxCache.Object);

			await orchestrator.StartSyncAsync();

			taxCache.Verify(t => t.Invalidate(), Times.Once,
				"a completed sync must drop the stale day-scoped tax report");
		}

		[Fact]
		public async Task NotifyDataDeletedAsync_InvalidatesTaxReportCache()
		{
			var syncState = new SyncStateService(new Mock<ISyncTrackingService>().Object, Mock.Of<ILocalDataReadinessProbe>());
			var taxCache = new Mock<ITaxReportCacheService>();
			var orchestrator = CreateOrchestrator(syncState, CompletingClient().Object, taxReportCacheService: taxCache.Object);

			await orchestrator.NotifyDataDeletedAsync();

			taxCache.Verify(t => t.Invalidate(), Times.Once,
				"deleting all local data makes the cached tax report stale by definition");
		}

		[Fact]
		public async Task StartSyncAsync_ForwardsForceFullSync_ToClient()
		{
			var syncState = new SyncStateService(new Mock<ISyncTrackingService>().Object, Mock.Of<ILocalDataReadinessProbe>());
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
			var probe = new Mock<ILocalDataReadinessProbe>();
			probe.Setup(p => p.HasSyncedDataAsync(It.IsAny<CancellationToken>())).ReturnsAsync(true);
			var syncState = new SyncStateService(tracking.Object, probe.Object);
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
			var syncState = new SyncStateService(tracking.Object, Mock.Of<ILocalDataReadinessProbe>());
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
		public async Task StartSyncAsync_WhenAlreadyRunning_IsSingleFlight()
		{
			var syncState = new SyncStateService(new Mock<ISyncTrackingService>().Object, Mock.Of<ILocalDataReadinessProbe>());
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
		public async Task StartSyncAsync_ProgressReports_AreForwardedToSyncState()
		{
			var syncState = new SyncStateService(new Mock<ISyncTrackingService>().Object, Mock.Of<ILocalDataReadinessProbe>());
			IProgress<(string action, int progress)>? capturedProgress = null;
			var client = new Mock<ISyncClient>();
			client
				.Setup(c => c.SyncPortfolio(It.IsAny<IProgress<(string action, int progress)>>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
				.Callback<IProgress<(string action, int progress)>, bool, CancellationToken>((p, _, _) => capturedProgress = p)
				.Returns(Task.CompletedTask);
			var orchestrator = CreateOrchestrator(syncState, client.Object);

			await orchestrator.StartSyncAsync();

			capturedProgress.Should().NotBeNull("the orchestrator must hand its progress reporter to the sync client");
			capturedProgress!.Report(("Downloading...", 42));

			// Progress<T> may marshal the callback through the captured SynchronizationContext,
			// so give it a moment to arrive before asserting on the state.
			var deadline = DateTime.UtcNow.AddSeconds(2);
			while (syncState.CurrentAction != "Downloading..." && DateTime.UtcNow < deadline)
			{
				await Task.Delay(25, TestContext.Current.CancellationToken);
			}

			syncState.CurrentAction.Should().Be("Downloading...");
			syncState.ProgressPercent.Should().Be(42);
		}

		[Fact]
		public async Task StartSyncAsync_ReleasesWakeLock_AndClearsWakeLockState()
		{
			var syncState = new SyncStateService(new Mock<ISyncTrackingService>().Object, Mock.Of<ILocalDataReadinessProbe>());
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
			var syncState = new SyncStateService(new Mock<ISyncTrackingService>().Object, Mock.Of<ILocalDataReadinessProbe>());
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