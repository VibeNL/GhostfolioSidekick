using AwesomeAssertions;
using GhostfolioSidekick.PortfolioViewer.WASM.Services;
using GhostfolioSidekick.PortfolioViewer.WASM.Services.ServerData;
using Moq;

namespace GhostfolioSidekick.PortfolioViewer.WASM.UnitTests.Services
{
	/// <summary>
	/// Tests for the sticky <see cref="DataScopeSelector"/>: the Local/Server decision is made ONCE per
	/// scope and cached, so later flips of SyncStateService.LocalDataReady within the same scope must
	/// NOT change it — mid-scope flips would mix local and server rows (the forbidden partial-data failure).
	/// Design note: the selector deliberately stays sticky; LocalDataReady transitions in BOTH directions
	/// (sync completion, data deletion) instead force an app-wide reload (forceBlazorReload) — triggered
	/// by the shared ScopeTransitionReloader used by DataReadinessGuard for gated pages and by Home's
	/// ungated sync path — so the new app instance re-decides the scope (to Local after a sync, to
	/// Server/the gate after a deletion).
	/// </summary>
	public class DataScopeSelectorTests
	{
		private static SyncStateService CreateSyncState(bool localDataReady)
		{
			var tracking = new Mock<ISyncTrackingService>();
			tracking.Setup(t => t.GetLastSyncTimeAsync()).ReturnsAsync(localDataReady ? new DateTime(2026, 1, 1) : (DateTime?)null);

			var probe = new Mock<ILocalDataReadinessProbe>();
			probe.Setup(p => p.HasSyncedDataAsync(It.IsAny<CancellationToken>())).ReturnsAsync(true);

			var syncState = new SyncStateService(tracking.Object, probe.Object);
			syncState.InitializeAsync().GetAwaiter().GetResult();
			return syncState;
		}

		[Fact]
		public void LocalDataNotReady_ShouldDecideServer()
		{
			var selector = new DataScopeSelector(CreateSyncState(localDataReady: false));

			selector.Scope.Should().Be(DataScope.Server);
			selector.UseServer.Should().BeTrue();
		}

		[Fact]
		public void LocalDataReady_ShouldDecideLocal()
		{
			var selector = new DataScopeSelector(CreateSyncState(localDataReady: true));

			selector.Scope.Should().Be(DataScope.Local);
			selector.UseServer.Should().BeFalse();
		}

		[Fact]
		public void Decision_ShouldBeSticky_WhenLocalDataBecomesReadyLater()
		{
			var syncState = CreateSyncState(localDataReady: false);
			var selector = new DataScopeSelector(syncState);

			selector.UseServer.Should().BeTrue();

			// Sync completes in this scope's lifetime: the decision must not flip mid-scope.
			syncState.Complete(DateTime.UtcNow);

			selector.Scope.Should().Be(DataScope.Server, "the scope decided Server once; the app reloads to a new scope after sync");
			selector.UseServer.Should().BeTrue();
		}

		[Fact]
		public void Decision_ShouldBeSticky_WhenLocalDataIsResetLater()
		{
			var syncState = CreateSyncState(localDataReady: true);
			var selector = new DataScopeSelector(syncState);

			selector.UseServer.Should().BeFalse();

			// Local data deleted in this scope's lifetime: still Local, never a half-server mix.
			syncState.ResetAfterDataDeleted();

			selector.Scope.Should().Be(DataScope.Local);
			selector.UseServer.Should().BeFalse();
		}
	}
}