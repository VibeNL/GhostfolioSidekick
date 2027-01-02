using AwesomeAssertions;
using GhostfolioSidekick.PortfolioViewer.WASM.Services;
using Moq;

namespace GhostfolioSidekick.PortfolioViewer.WASM.UnitTests.Services
{
	public class SyncStateServiceTests
	{
		private static SyncStateService CreateService(ISyncTrackingService? trackingService = null, bool localHasData = true)
		{
			var probe = new Mock<ILocalDataReadinessProbe>();
			probe.Setup(p => p.HasSyncedDataAsync(It.IsAny<CancellationToken>())).ReturnsAsync(localHasData);
			return new SyncStateService(trackingService ?? new Mock<ISyncTrackingService>().Object, probe.Object);
		}

		[Fact]
		public void InitialState_IsIdleAndNotReady()
		{
			var service = CreateService();

			service.IsSyncing.Should().BeFalse();
			service.Phase.Should().Be(SyncPhase.Idle);
			service.ProgressPercent.Should().Be(0);
			service.LocalDataReady.Should().BeFalse();
			service.LastSyncCompletedAt.Should().BeNull();
			service.BannerDismissed.Should().BeFalse();
			service.LastError.Should().BeNull();
			service.ScreenWakeLockActive.Should().BeFalse();
		}

		[Fact]
		public async Task InitializeAsync_WithPreviousSync_SetsLocalDataReady()
		{
			var lastSync = new DateTime(2026, 12, 1, 10, 30, 0);
			var tracking = new Mock<ISyncTrackingService>();
			tracking.Setup(t => t.GetLastSyncTimeAsync()).ReturnsAsync(lastSync);
			var service = CreateService(tracking.Object);

			await service.InitializeAsync();

			service.LocalDataReady.Should().BeTrue();
			service.LastSyncCompletedAt.Should().Be(lastSync);
		}

		[Fact]
		public async Task InitializeAsync_WithoutPreviousSync_StaysNotReady()
		{
			var tracking = new Mock<ISyncTrackingService>();
			tracking.Setup(t => t.GetLastSyncTimeAsync()).ReturnsAsync((DateTime?)null);
			var service = CreateService(tracking.Object);

			await service.InitializeAsync();

			service.LocalDataReady.Should().BeFalse();
			service.LastSyncCompletedAt.Should().BeNull();
		}

		[Fact]
		public async Task InitializeAsync_WhenMarkerPresentButLocalDbEmpty_ClearsMarkerAndStaysNotReady()
		{
			var tracking = new Mock<ISyncTrackingService>();
			tracking.Setup(t => t.GetLastSyncTimeAsync()).ReturnsAsync(new DateTime(2026, 12, 1));
			var service = CreateService(tracking.Object, localHasData: false);

			await service.InitializeAsync();

			service.LocalDataReady.Should().BeFalse("an empty or unusable database behind the marker must not claim readiness");
			service.LastSyncCompletedAt.Should().BeNull();
			tracking.Verify(t => t.ClearSyncTimeAsync(), Times.Once,
				"the stale marker must be cleared so the next sync is a full sync that repopulates the database");
		}

		[Fact]
		public async Task InitializeAsync_WhenMarkerClearFails_DoesNotPropagate()
		{
			var tracking = new Mock<ISyncTrackingService>();
			tracking.Setup(t => t.GetLastSyncTimeAsync()).ReturnsAsync(new DateTime(2026, 12, 1));
			tracking.Setup(t => t.ClearSyncTimeAsync()).ThrowsAsync(new InvalidOperationException("storage offline"));
			var service = CreateService(tracking.Object, localHasData: false);

			var act = async () => await service.InitializeAsync();

			await act.Should().NotThrowAsync("InitializeAsync must never throw, even when clearing the stale marker fails");
			service.LocalDataReady.Should().BeFalse();
		}

		[Fact]
		public async Task InitializeAsync_WhenTrackingThrows_DoesNotPropagate()
		{
			var tracking = new Mock<ISyncTrackingService>();
			tracking.Setup(t => t.GetLastSyncTimeAsync()).ThrowsAsync(new InvalidOperationException("storage offline"));
			var service = CreateService(tracking.Object);

			var act = async () => await service.InitializeAsync();

			await act.Should().NotThrowAsync();
			service.LocalDataReady.Should().BeFalse();
		}

		[Fact]
		public void StartSync_SetsSyncingState_AndRaisesEvent()
		{
			var service = CreateService();
			var raised = 0;
			service.OnChanged += () => raised++;

			service.StartSync("Starting sync...");

			service.IsSyncing.Should().BeTrue();
			service.Phase.Should().Be(SyncPhase.Syncing);
			service.CurrentAction.Should().Be("Starting sync...");
			service.ProgressPercent.Should().Be(0);
			raised.Should().Be(1);
		}

		[Fact]
		public void ReportProgress_UpdatesState_AndClampsPercent()
		{
			var service = CreateService();

			service.ReportProgress("Downloading...", 150);

			service.CurrentAction.Should().Be("Downloading...");
			service.ProgressPercent.Should().Be(100);

			service.ReportProgress("Downloading...", -5);

			service.ProgressPercent.Should().Be(0);
		}

		[Fact]
		public async Task ReportProgress_CoalescesRapidUpdates()
		{
			var service = CreateService();
			var raised = 0;
			service.OnChanged += () => raised++;

			for (var i = 0; i < 20; i++)
			{
				service.ReportProgress($"Step {i}", i * 5);
			}

			// Give the coalescing window (250 ms) time to flush the single delayed notification.
			await Task.Delay(600, TestContext.Current.CancellationToken);

			raised.Should().BeGreaterThanOrEqualTo(1, "at least one coalesced notification must reach subscribers");
			raised.Should().BeLessThanOrEqualTo(5, "20 rapid reports must be coalesced into a handful of renders, not 20");
			service.CurrentAction.Should().Be("Step 19", "subscribers always observe the latest state");
			service.ProgressPercent.Should().Be(95);
		}

		[Fact]
		public void Complete_SetsCompletedState_AndMarksLocalDataReady()
		{
			var service = CreateService();
			var completedAt = new DateTime(2026, 12, 21, 9, 0, 0);

			service.StartSync("Starting sync...");
			service.Complete(completedAt);

			service.IsSyncing.Should().BeFalse();
			service.Phase.Should().Be(SyncPhase.Completed);
			service.LocalDataReady.Should().BeTrue();
			service.LastSyncCompletedAt.Should().Be(completedAt);
			service.ProgressPercent.Should().Be(100);
		}

		[Fact]
		public void Fail_StoresError_AndDowngradesLocalDataReady()
		{
			var service = CreateService();

			service.StartSync("Starting sync...");
			service.Fail("boom");

			service.IsSyncing.Should().BeFalse();
			service.Phase.Should().Be(SyncPhase.Failed);
			service.LastError.Should().Be("boom");
			service.LocalDataReady.Should().BeFalse();
		}

		[Fact]
		public void Fail_AfterCompletedSync_InvalidatesLocalDataReadiness()
		{
			var service = CreateService();

			service.StartSync("Starting sync...");
			service.Complete(new DateTime(2026, 12, 20, 8, 0, 0));

			// A re-sync failed midway: the tables may have been cleared or only partially
			// repopulated, so readiness (and the in-session completion stamp) must be dropped —
			// the guards must show the not-synced gate instead of exposing partial data.
			service.StartSync("Starting sync...");
			service.Fail("boom");

			service.Phase.Should().Be(SyncPhase.Failed);
			service.LastError.Should().Be("boom");
			service.LocalDataReady.Should().BeFalse("a failed run may leave an empty or partial database behind");
			service.LastSyncCompletedAt.Should().BeNull();
		}

		[Fact]
		public void DismissBanner_SetsFlag_AndRaisesEventExactlyOnce()
		{
			var service = CreateService();
			var raised = 0;
			service.OnChanged += () => raised++;

			service.DismissBanner();
			service.DismissBanner();

			service.BannerDismissed.Should().BeTrue();
			raised.Should().Be(1, "redundant dismissals must not trigger extra renders");
		}

		[Fact]
		public void ResetAfterDataDeleted_ClearsReadiness_AndRestoresBanner()
		{
			var service = CreateService();
			service.StartSync("Starting sync...");
			service.Complete(new DateTime(2026, 12, 20, 8, 0, 0));
			service.DismissBanner();

			service.ResetAfterDataDeleted();

			service.IsSyncing.Should().BeFalse();
			service.Phase.Should().Be(SyncPhase.Idle);
			service.LocalDataReady.Should().BeFalse();
			service.LastSyncCompletedAt.Should().BeNull();
			service.BannerDismissed.Should().BeFalse();
			service.LastError.Should().BeNull();
			service.ProgressPercent.Should().Be(0);
		}

		[Fact]
		public void SetWakeLockActive_RaisesEventOnlyOnChange()
		{
			var service = CreateService();
			var raised = 0;
			service.OnChanged += () => raised++;

			service.SetWakeLockActive(true);
			service.SetWakeLockActive(true);
			service.SetWakeLockActive(false);

			service.ScreenWakeLockActive.Should().BeFalse();
			raised.Should().Be(2);
		}

		[Fact]
		public async Task Dispose_StopsPendingNotifications()
		{
			var service = CreateService();
			var raised = 0;
			service.OnChanged += () => raised++;

			service.StartSync("Starting sync...");
			service.ReportProgress("Downloading...", 50);
			var raisedBefore = raised;

			service.Dispose();

			// Wait beyond the coalescing window: no further notifications may reach subscribers.
			await Task.Delay(400, TestContext.Current.CancellationToken);
			raised.Should().Be(raisedBefore, "a disposed service must not raise further notifications");
		}
	}
}