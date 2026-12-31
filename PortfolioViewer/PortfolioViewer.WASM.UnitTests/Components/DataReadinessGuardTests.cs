using AwesomeAssertions;
using Bunit;
using GhostfolioSidekick.PortfolioViewer.WASM.Components;
using GhostfolioSidekick.PortfolioViewer.WASM.Data.Services;
using GhostfolioSidekick.PortfolioViewer.WASM.Services;
using GhostfolioSidekick.PortfolioViewer.WASM.Services.ServerData;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;
using Microsoft.JSInterop.Infrastructure;
using Moq;

namespace GhostfolioSidekick.PortfolioViewer.WASM.UnitTests.Components
{
	/// <summary>
	/// Tests for the DataReadinessGuard: it must keep local content suppressed while local data is
	/// not ready (unless the server fallback serves it silently — no banner), keep content suppressed
	/// through the post-transition app reload (a page mounted during an unreliable state may have
	/// captured a stale/partial snapshot that must never render), force a full app reload on
	/// LocalDataReady transitions (sync completion, data deletion, and failed syncs) so the sticky
	/// data scope is re-decided — detection and the reload itself live in the shared
	/// ScopeTransitionReloader registered below — keep the transition state visible when the JS reload
	/// fails instead of ever exposing the stale snapshot, use the server health probe to decide
	/// between "silently render server data" and "error panel" while local data is not ready, and keep
	/// server data on screen during a server-scope sync behind only a slim progress strip (a
	/// full-screen syncing panel is reserved for re-syncing local data).
	/// </summary>
	public class DataReadinessGuardTests : BunitContext
	{
		private readonly Mock<ISyncTrackingService> _tracking;
		private readonly SyncStateService _syncState;
		private readonly Mock<IJSRuntime> _jsRuntime;
		private readonly Mock<IServerDataAvailabilityProbe> _serverProbe;

		public DataReadinessGuardTests()
		{
			_tracking = new Mock<ISyncTrackingService>();
			_tracking.Setup(t => t.GetLastSyncTimeAsync()).ReturnsAsync((DateTime?)null);
			var probe = new Mock<ILocalDataReadinessProbe>();
			probe.Setup(p => p.HasSyncedDataAsync(It.IsAny<CancellationToken>())).ReturnsAsync(true);
			_syncState = new SyncStateService(_tracking.Object, probe.Object);

			_jsRuntime = new Mock<IJSRuntime>();

			// Default: server unreachable — the gate keeps its error panel (legacy behavior).
			_serverProbe = new Mock<IServerDataAvailabilityProbe>();
			_serverProbe.Setup(p => p.IsAvailableAsync(It.IsAny<CancellationToken>())).ReturnsAsync(false);

			Services.AddSingleton(_syncState);
			Services.AddSingleton(_ => new SyncOrchestrator(
				_syncState,
				Mock.Of<IWakeLockService>(),
				_tracking.Object,
				Mock.Of<IServiceScopeFactory>(),
				Mock.Of<ITaxReportCacheService>(),
				Mock.Of<ILogger<SyncOrchestrator>>()));

			// The guard delegates transition detection and the forced reload to the shared service;
			// it subscribes to _syncState on construction, before the guard mounts.
			Services.AddSingleton(_ => new ScopeTransitionReloader(
				_syncState,
				_jsRuntime.Object,
				Mock.Of<ILogger<ScopeTransitionReloader>>()));

			Services.AddSingleton(_jsRuntime.Object);
			Services.AddSingleton(_serverProbe.Object);
		}

		private IRenderedComponent<DataReadinessGuard> RenderGuard(bool localOnly = false)
		{
			RenderFragment content = builder =>
			{
				builder.OpenElement(0, "div");
				builder.AddAttribute(1, "data-testid", "protected-content");
				builder.AddContent(2, "protected data");
				builder.CloseElement();
			};

			return Render<DataReadinessGuard>(parameters =>
			{
				parameters.Add(x => x.ChildContent, content);
				if (localOnly)
				{
					parameters.Add(x => x.LocalOnly, true);
				}
			});
		}

		[Fact]
		public void NotSynced_ShouldShowGate_AndHideChildContent()
		{
			var cut = RenderGuard();

			cut.Find(".data-readiness-not-synced");
			cut.FindAll("[data-testid='protected-content']").Should().BeEmpty("child content must not render while data is not synced");
		}

		[Fact]
		public async Task Syncing_WithLocalDataReady_ShouldShowFullScreenPanel_AndHideChildContent()
		{
			// Re-syncing local data: a full sync clears the tables mid-flight, so the full-screen panel
			// must keep hiding the (about-to-be-partial) local content — existing behavior, pinned.
			_tracking.Setup(t => t.GetLastSyncTimeAsync()).ReturnsAsync(new DateTime(2026, 1, 1));
			await _syncState.InitializeAsync();
			_syncState.StartSync("Syncing...");

			var cut = RenderGuard();

			cut.Find(".data-readiness-syncing");
			cut.FindAll("[data-testid='protected-content']").Should().BeEmpty("local content must not render while a local sync is running");
			cut.FindAll(".data-readiness-sync-strip").Should().BeEmpty("the slim progress strip is only for server-scope syncs");
		}

		[Fact]
		public void Syncing_ServerScope_ShouldKeepChildContentVisible_WithSlimProgressStrip()
		{
			// Server scope with the server REACHABLE: local data was never synced, so the sync runs
			// while the page renders the server fallback. The content must stay on screen — only a
			// slim, non-blocking progress strip is added, never the full-screen panel that would
			// replace visible data.
			_serverProbe.Setup(p => p.IsAvailableAsync(It.IsAny<CancellationToken>())).ReturnsAsync(true);
			_syncState.StartSync("Syncing...");
			_syncState.ReportProgress("Syncing accounts", 42);

			var cut = RenderGuard();

			cut.Find("[data-testid='protected-content']").Should().NotBeNull("server data must stay visible during a server-scope sync");
			cut.Find(".data-readiness-sync-strip");
			cut.Find(".data-readiness-sync-caption").TextContent.Should().Contain("Syncing accounts",
				"the strip must show the current sync action");
			cut.Find(".progress").GetAttribute("aria-valuenow").Should().Be("42", "the strip must reflect the sync progress");
			cut.FindAll(".data-readiness-gate").Should().BeEmpty("a server-scope sync must not replace the page with a full-screen panel");
			cut.Markup.Should().NotContain("Showing server data", "no sync messaging may claim the user is seeing server data");
		}

		[Fact]
		public void Syncing_ServerScope_Unreachable_ShouldShowFullScreenPanel_AndHideChildContent()
		{
			// The user clicked "Sync now" from the not-synced panel while the server is unreachable:
			// the server fallback would render a broken page, so the full-screen syncing panel stays.
			_serverProbe.Setup(p => p.IsAvailableAsync(It.IsAny<CancellationToken>())).ReturnsAsync(false);
			_syncState.StartSync("Syncing...");

			var cut = RenderGuard();

			cut.Find(".data-readiness-syncing");
			cut.FindAll("[data-testid='protected-content']").Should().BeEmpty("the unreachable server fallback must not render during the sync");
			cut.FindAll(".data-readiness-sync-strip").Should().BeEmpty("the strip only applies when the server is reachable");
		}

		[Fact]
		public void Syncing_LocalOnlyWithoutLocalData_ShouldKeepFullScreenPanel_AndHideChildContent()
		{
			// Local-only pages can never be served by the server fallback: even while a sync runs,
			// local-only content must not render over a missing local database — the full-screen
			// syncing panel stays instead of the server-scope strip.
			_syncState.StartSync("Syncing...");

			var cut = RenderGuard(localOnly: true);

			cut.Find(".data-readiness-syncing");
			cut.FindAll("[data-testid='protected-content']").Should().BeEmpty("local-only content must not render without local data");
			cut.FindAll(".data-readiness-sync-strip").Should().BeEmpty("the server-scope strip must not render for local-only pages");
		}

		[Fact]
		public async Task Ready_ShouldShowChildContent_Immediately()
		{
			_tracking.Setup(t => t.GetLastSyncTimeAsync()).ReturnsAsync(new DateTime(2026, 1, 1));
			await _syncState.InitializeAsync();

			var cut = RenderGuard();

			cut.Find("[data-testid='protected-content']").Should().NotBeNull();
			cut.FindAll(".data-readiness-gate").Should().BeEmpty();
		}

		[Fact]
		public void CompletingSync_AfterMountDuringSync_ShouldForceReload_AndKeepContentHidden()
		{
			// Mount while a sync is running: the page's own data load may capture a stale snapshot.
			// Server scope with the server reachable (the strip scenario).
			_serverProbe.Setup(p => p.IsAvailableAsync(It.IsAny<CancellationToken>())).ReturnsAsync(true);
			_syncState.StartSync("Syncing...");
			var cut = RenderGuard();

			// Server scope (no local data yet): the server-fallback content stays visible with the slim
			// progress strip while the sync runs.
			cut.Find(".data-readiness-sync-strip");
			cut.Find("[data-testid='protected-content']").Should().NotBeNull();

			// Sync completes: the app must reload so the page re-reads the freshly synced database.
			// The protected content must NOT render in the meantime — a snapshot captured during the
			// sync may be partial, and rendering it while the reload is in flight is the race.
			_syncState.Complete(DateTime.UtcNow);

			cut.WaitForAssertion(() =>
			{
				// InvokeVoidAsync dispatches InvokeAsync<IJSVoidResult>; Moq ignores generic type arguments when
				// matching, so an InvokeAsync<object> setup would hijack this call and fail the return-type cast.
				_jsRuntime.Verify(js => js.InvokeAsync<IJSVoidResult>("forceBlazorReload", It.IsAny<object?[]?>()), Times.Once);
			});

			cut.FindAll("[data-testid='protected-content']").Should().BeEmpty("child content must stay hidden until the reload restarts the app");
			cut.Find(".data-readiness-reloading");
		}

		[Fact]
		public void CompletingSync_WhenReloadFails_ShouldKeepTransitionState_AndNeverExposeSnapshot()
		{
			// The shared reloader keeps AwaitingReload set on failure (single failure-handling point):
			// the transition spinner with the manual-reload hint stays visible and the stale/partial
			// snapshot must never render.
			_jsRuntime.Setup(js => js.InvokeAsync<IJSVoidResult>("forceBlazorReload", It.IsAny<object?[]?>()))
				.ThrowsAsync(new InvalidOperationException("reload blocked"));

			_syncState.StartSync("Syncing...");
			var cut = RenderGuard();

			_syncState.Complete(DateTime.UtcNow);

			cut.WaitForAssertion(() =>
			{
				cut.Find(".data-readiness-reloading");
				cut.Find(".data-readiness-reloading").TextContent.Should().Contain("reload the page manually",
					"the helper text must point at the manual reload fallback");
				cut.FindAll("[data-testid='protected-content']").Should().BeEmpty("a failed reload must never expose the stale/partial snapshot");
			});
		}

		[Fact]
		public void RemountAfterFailedReload_ShouldKeepRefreshingState_BaselineMustNotClearAwaitingReload()
		{
			// After a failed reload, navigating mounts the guard again and CaptureBaseline() runs
			// again. The baseline must NOT clear AwaitingReload: the refreshing-state protection has
			// to survive navigation until a manual page reload (app restart) or a new sync run —
			// otherwise a remount silently drops the protection over a failed-reload database.
			_jsRuntime.Setup(js => js.InvokeAsync<IJSVoidResult>("forceBlazorReload", It.IsAny<object?[]?>()))
				.ThrowsAsync(new InvalidOperationException("reload blocked"));

			_syncState.StartSync("Syncing...");
			var firstCut = RenderGuard();

			_syncState.Complete(DateTime.UtcNow);
			firstCut.WaitForAssertion(() => firstCut.Find(".data-readiness-reloading"));

			// Simulate navigation: a fresh guard instance runs CaptureBaseline again.
			var secondCut = RenderGuard();

			secondCut.Find(".data-readiness-reloading");
			secondCut.FindAll("[data-testid='protected-content']").Should().BeEmpty("the refreshing-state protection must survive a remount after a failed reload");
		}

		[Fact]
		public void NewSync_AfterPendingReload_ShouldSupersedeReloadState_AndShowSyncingGate()
		{
			// The JS reload resolves without restarting the app (the loose mock returns immediately), so
			// ScopeTransitionReloader.AwaitingReload stays set. A NEW sync must supersede that pending
			// state — otherwise the next completion is skipped by the !AwaitingReload guard and the
			// transition spinner sticks forever.
			_syncState.StartSync("Syncing...");
			var cut = RenderGuard();

			_syncState.Complete(DateTime.UtcNow);
			cut.WaitForAssertion(() => cut.Find(".data-readiness-reloading"));

			_syncState.StartSync("Starting sync...");

			cut.WaitForAssertion(() =>
			{
				cut.Find(".data-readiness-syncing");
				cut.FindAll(".data-readiness-reloading").Should().BeEmpty("a new run supersedes the pending reload state");
			});
		}

		[Fact]
		public async Task Ready_Mounted_WhenLocalDataDeleted_ShouldForceReload_ForScopeReDecision()
		{
			_tracking.Setup(t => t.GetLastSyncTimeAsync()).ReturnsAsync(new DateTime(2026, 1, 1));
			await _syncState.InitializeAsync();

			var cut = RenderGuard();
			cut.Find("[data-testid='protected-content']").Should().NotBeNull();

			// Local data deleted in this scope's lifetime: the sticky selector would stay pinned to
			// the now-empty local database, so the app must reload to re-decide the scope (symmetric
			// to the sync-completion reload).
			_syncState.ResetAfterDataDeleted();

			cut.WaitForAssertion(() =>
			{
				_jsRuntime.Verify(js => js.InvokeAsync<IJSVoidResult>("forceBlazorReload", It.IsAny<object?[]?>()), Times.Once);
			});

			cut.FindAll("[data-testid='protected-content']").Should().BeEmpty("stale local content must stop rendering immediately");
			cut.Find(".data-readiness-reloading");
		}

		[Fact]
		public async Task FailedSync_WhenMountedWithReadyData_ShouldForceReload_NeverExposePartialLocalContent()
		{
			_tracking.Setup(t => t.GetLastSyncTimeAsync()).ReturnsAsync(new DateTime(2026, 1, 1));
			await _syncState.InitializeAsync();

			// Server reachable: without the transition reload, the guard's server fallback would
			// render the Local-pinned scope's now-empty/partial database silently.
			_serverProbe.Setup(p => p.IsAvailableAsync(It.IsAny<CancellationToken>())).ReturnsAsync(true);

			var cut = RenderGuard();
			cut.Find("[data-testid='protected-content']").Should().NotBeNull();

			// A failed sync leaves an empty/partial database behind and downgrades readiness
			// (SyncStateService.Fail): that is a readiness transition too — the app must reload so
			// the sticky scope is re-decided instead of silently serving partial local data.
			_syncState.StartSync("Syncing...");
			_syncState.Fail("sync exploded");

			cut.WaitForAssertion(() =>
			{
				_jsRuntime.Verify(js => js.InvokeAsync<IJSVoidResult>("forceBlazorReload", It.IsAny<object?[]?>()), Times.Once);
			});

			cut.FindAll("[data-testid='protected-content']").Should().BeEmpty("partial local content must never render after a failed sync");
			cut.Find(".data-readiness-reloading");
			cut.FindAll(".data-readiness-server-banner").Should().BeEmpty("the server-data banner is gone; nothing may claim server data over local content");
		}

		[Fact]
		public async Task CompletingSync_WhenMountedWithReadyData_ShouldNotForceReload()
		{
			_tracking.Setup(t => t.GetLastSyncTimeAsync()).ReturnsAsync(new DateTime(2026, 1, 1));
			await _syncState.InitializeAsync();

			var cut = RenderGuard();
			cut.Find("[data-testid='protected-content']").Should().NotBeNull();

			// A later sync must not trigger the reload: the mounted snapshot was complete.
			_syncState.StartSync("Syncing...");
			_syncState.Complete(DateTime.UtcNow);

			cut.WaitForAssertion(() => cut.Find("[data-testid='protected-content']"));
			_jsRuntime.Verify(js => js.InvokeAsync<IJSVoidResult>("forceBlazorReload", It.IsAny<object?[]?>()), Times.Never);
		}

		[Fact]
		public void NotSynced_ServerReachable_ShouldShowChildContent_Silently_WithoutBanner()
		{
			_serverProbe.Setup(p => p.IsAvailableAsync(It.IsAny<CancellationToken>())).ReturnsAsync(true);

			var cut = RenderGuard();

			cut.Find("[data-testid='protected-content']").Should().NotBeNull("server data must render when the server is reachable");
			cut.FindAll(".data-readiness-server-banner").Should().BeEmpty("the server-data banner was removed: no screen may nag about the data source");
			cut.Markup.Should().NotContain("Showing server data", "the server-data message must not render anywhere on the page");
			cut.FindAll(".data-readiness-not-synced").Should().BeEmpty("the error panel must not render when server data is available");
			cut.FindAll(".data-readiness-gate").Should().BeEmpty("the server-data branch is not a gate state");
		}

		[Fact]
		public void NotSynced_ServerUnreachable_ShouldShowErrorPanel_WithSyncNowAffordance()
		{
			// Default mock: probe reports the server is unreachable.
			var cut = RenderGuard();

			cut.Find(".data-readiness-not-synced").Should().NotBeNull();
			cut.FindAll("[data-testid='protected-content']").Should().BeEmpty("child content must not render when neither source can serve data");
			cut.Find(".data-readiness-not-synced button").TextContent.Should().Contain("Sync now", "the Sync-now affordance must stay");
		}

		[Fact]
		public void NotSynced_ProbeTimesOut_ShouldShowErrorPanel_NotThrow()
		{
			// The startup probe is bounded by a short timeout; a stalled connection (the mobile scenario
			// this PR targets) surfaces as OperationCanceledException, which the guard must map to
			// "unreachable" — not let escape OnInitializedAsync and crash the page render.
			_serverProbe.Setup(p => p.IsAvailableAsync(It.IsAny<CancellationToken>()))
				.ThrowsAsync(new OperationCanceledException());

			var cut = RenderGuard();

			cut.Find(".data-readiness-not-synced").Should().NotBeNull("a timed-out probe means the server is unreachable");
			cut.FindAll("[data-testid='protected-content']").Should().BeEmpty("child content must not render when neither source can serve data");
		}

		[Fact]
		public async Task Ready_ShouldNotProbeServer()
		{
			_tracking.Setup(t => t.GetLastSyncTimeAsync()).ReturnsAsync(new DateTime(2026, 1, 1));
			await _syncState.InitializeAsync();

			RenderGuard();

			_serverProbe.Verify(p => p.IsAvailableAsync(It.IsAny<CancellationToken>()), Times.Never, "local data is ready: no server probe needed");
		}

		[Fact]
		public void LocalOnly_NotSynced_EvenIfServerReachable_ShouldShowNotSyncedPanel()
		{
			// Even with the server reachable, local-only content (raw SQLite reads) must never render
			// through the server fallback — that would be factually wrong and partial.
			_serverProbe.Setup(p => p.IsAvailableAsync(It.IsAny<CancellationToken>())).ReturnsAsync(true);

			var cut = RenderGuard(localOnly: true);

			cut.Find(".data-readiness-not-synced").Should().NotBeNull();
			cut.FindAll("[data-testid='protected-content']").Should().BeEmpty("local-only content must not render without local data");
			cut.FindAll(".data-readiness-server-banner").Should().BeEmpty("the server-data banner must never render over local-only content");
		}

		[Fact]
		public void LocalOnly_ShouldNeverProbeServer()
		{
			RenderGuard(localOnly: true);

			_serverProbe.Verify(p => p.IsAvailableAsync(It.IsAny<CancellationToken>()), Times.Never, "LocalOnly pages skip the server probe entirely");
		}

		[Fact]
		public async Task LocalOnly_Ready_ShouldShowChildContent()
		{
			_tracking.Setup(t => t.GetLastSyncTimeAsync()).ReturnsAsync(new DateTime(2026, 1, 1));
			await _syncState.InitializeAsync();

			var cut = RenderGuard(localOnly: true);

			cut.Find("[data-testid='protected-content']").Should().NotBeNull();
			cut.FindAll(".data-readiness-gate").Should().BeEmpty();
			cut.FindAll(".data-readiness-server-banner").Should().BeEmpty();
		}
	}
}