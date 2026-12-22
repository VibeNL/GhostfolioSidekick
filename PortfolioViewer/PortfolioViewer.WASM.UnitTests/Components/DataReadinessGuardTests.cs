using AwesomeAssertions;
using Bunit;
using GhostfolioSidekick.PortfolioViewer.WASM.Components;
using GhostfolioSidekick.PortfolioViewer.WASM.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;
using Moq;

namespace GhostfolioSidekick.PortfolioViewer.WASM.UnitTests.Components
{
	/// <summary>
	/// Tests for the DataReadinessGuard: it must suppress child content until local data is
	/// ready, and force a full app reload when a page mounted during an unreliable state
	/// (syncing or never synced) observes a completed sync — otherwise a stale/partial snapshot
	/// loaded during the sync would be rendered as soon as the gate opens.
	/// </summary>
	public class DataReadinessGuardTests : BunitContext
	{
		private readonly Mock<ISyncTrackingService> _tracking;
		private readonly SyncStateService _syncState;
		private readonly Mock<IJSRuntime> _jsRuntime;

		public DataReadinessGuardTests()
		{
			_tracking = new Mock<ISyncTrackingService>();
			_tracking.Setup(t => t.GetLastSyncTimeAsync()).ReturnsAsync((DateTime?)null);
			_syncState = new SyncStateService(_tracking.Object);

			_jsRuntime = new Mock<IJSRuntime>();

			Services.AddSingleton(_syncState);
			Services.AddSingleton(_ => new SyncOrchestrator(
				_syncState,
				Mock.Of<IWakeLockService>(),
				_tracking.Object,
				Mock.Of<IServiceScopeFactory>(),
				Mock.Of<ILogger<SyncOrchestrator>>()));
			Services.AddSingleton(_jsRuntime.Object);
		}

		private IRenderedComponent<DataReadinessGuard> RenderGuard()
		{
			RenderFragment content = builder =>
			{
				builder.OpenElement(0, "div");
				builder.AddAttribute(1, "data-testid", "protected-content");
				builder.AddContent(2, "protected data");
				builder.CloseElement();
			};

			return Render<DataReadinessGuard>(parameters => parameters.Add(x => x.ChildContent, content));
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
	}
}