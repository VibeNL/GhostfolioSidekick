using AwesomeAssertions;
using Bunit;
using GhostfolioSidekick.PortfolioViewer.WASM.Components;
using GhostfolioSidekick.PortfolioViewer.WASM.Services;
using GhostfolioSidekick.PortfolioViewer.WASM.Services.ServerData;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;
using Moq;

namespace GhostfolioSidekick.PortfolioViewer.WASM.UnitTests.Components
{
	/// <summary>
	/// Tests for the DataReadinessGuard: it must suppress child content until local data is
	/// ready, force a full app reload when a page mounted during an unreliable state
	/// (syncing or never synced) observes a completed sync — otherwise a stale/partial snapshot
	/// loaded during the sync would be rendered as soon as the gate opens — and use the server
	/// health probe to decide between "render server data behind a banner" and "error panel"
	/// while local data is not ready.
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
			_syncState = new SyncStateService(_tracking.Object);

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
				Mock.Of<ILogger<SyncOrchestrator>>()));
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
		public void Syncing_ShouldShowSpinnerGate_AndHideChildContent()
		{
			_syncState.StartSync("Syncing...");

			var cut = RenderGuard();

			cut.Find(".data-readiness-syncing");
			cut.FindAll("[data-testid='protected-content']").Should().BeEmpty("child content must not render while a sync is running");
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
		public void CompletingSync_AfterMountDuringSync_ShouldForceReload_AndOpenGate()
		{
			// Mount while a sync is running: the page's own data load may capture a stale snapshot.
			_syncState.StartSync("Syncing...");
			var cut = RenderGuard();
			cut.Find(".data-readiness-syncing");

			// Sync completes: the gate opens and the app must reload so the page re-reads
			// the freshly synced database instead of the stale snapshot.
			_syncState.Complete(DateTime.UtcNow);

			cut.WaitForAssertion(() =>
			{
#pragma warning disable BL0010
				_jsRuntime.Verify(js => js.InvokeAsync<object>("forceBlazorReload", It.IsAny<object?[]?>()), Times.Once);
#pragma warning restore BL0010
			});

			cut.WaitForAssertion(() => cut.Find("[data-testid='protected-content']"));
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
#pragma warning disable BL0010
			_jsRuntime.Verify(js => js.InvokeAsync<object>("forceBlazorReload", It.IsAny<object?[]?>()), Times.Never);
#pragma warning restore BL0010
		}

		[Fact]
		public void NotSynced_ServerReachable_ShouldShowChildContent_AndServerBanner()
		{
			_serverProbe.Setup(p => p.IsAvailableAsync(It.IsAny<CancellationToken>())).ReturnsAsync(true);

			var cut = RenderGuard();

			cut.Find("[data-testid='protected-content']").Should().NotBeNull("server data must render when the server is reachable");
			cut.Find(".data-readiness-server-banner").Should().NotBeNull("the banner must tell the user they are seeing server data");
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
			// behind the "showing server data" banner — that would be factually wrong and partial.
			_serverProbe.Setup(p => p.IsAvailableAsync(It.IsAny<CancellationToken>())).ReturnsAsync(true);

			var cut = RenderGuard(localOnly: true);

			cut.Find(".data-readiness-not-synced").Should().NotBeNull();
			cut.FindAll("[data-testid='protected-content']").Should().BeEmpty("local-only content must not render without local data");
			cut.FindAll(".data-readiness-server-banner").Should().BeEmpty("the banner must never claim server data over local-only content");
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