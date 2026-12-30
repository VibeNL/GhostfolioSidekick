using Microsoft.JSInterop;

namespace GhostfolioSidekick.PortfolioViewer.WASM.Services
{
	/// <summary>
	/// Single implementation of the readiness-transition safety invariant shared by
	/// DataReadinessGuard (gated pages) and Home's ungated sync path: when LocalDataReady flips
	/// after mount — a sync completed while the app mounted unreliably, or local data was deleted
	/// while it mounted ready — the sticky IDataScopeSelector decision is stale, so a full app
	/// reload (forceBlazorReload) is forced exactly once per transition. Consumers keep rendering
	/// their "refreshing" state (never a stale or partial snapshot) until the reload actually
	/// restarts the app; after a successful reload the fresh app instance re-decides the scope.
	/// <para>
	/// Failure handling lives here too: a failed reload is logged once and
	/// <see cref="AwaitingReload"/> stays set, so no consumer can fall back to rendering data that
	/// may be stale or partial.
	/// </para>
	/// Singleton. Consumers call <see cref="CaptureBaseline"/> once at mount and render against
	/// <see cref="AwaitingReload"/>. The subscription happens in the constructor, i.e. before any
	/// consumer resolves this service and subscribes its own OnChanged handler, so AwaitingReload
	/// is always up to date when consumers re-render.
	/// </summary>
	public sealed class ScopeTransitionReloader
	{
		private readonly SyncStateService syncState;
		private readonly IJSRuntime jsRuntime;
		private readonly ILogger<ScopeTransitionReloader> logger;

		/// <summary>
		/// True when the app mounted while data was unreliable (a sync was running or none had ever
		/// completed). A mount-time data load may then have captured a stale/partial snapshot; on
		/// sync completion the app must reload so freshly synced data is rendered instead.
		/// </summary>
		private bool mountedWhileUnreliable;

		/// <summary>
		/// True when local data was ready at mount. A later transition to not-ready (local data
		/// deleted) must reload the app as well: the sticky IDataScopeSelector would otherwise stay
		/// pinned to the now-empty local database while gated pages advertise server data.
		/// </summary>
		private bool mountedWithLocalDataReady;

		public ScopeTransitionReloader(
			SyncStateService syncState,
			IJSRuntime jsRuntime,
			ILogger<ScopeTransitionReloader> logger)
		{
			this.syncState = syncState;
			this.jsRuntime = jsRuntime;
			this.logger = logger;

			syncState.OnChanged += OnSyncStateChanged;
		}

		/// <summary>
		/// True while a post-transition app reload is pending (in flight, failed, or resolved without
		/// restarting the app). Consumers must keep their refreshing state visible instead of
		/// rendering a snapshot that may be stale or partial.
		/// </summary>
		public bool AwaitingReload { get; private set; }

		/// <summary>
		/// Records the readiness baseline at mount. Both flags are consumed once a transition has
		/// been handled, so each transition forces exactly one reload and a new sync run supersedes
		/// any pending reload state.
		/// </summary>
		public void CaptureBaseline()
		{
			mountedWhileUnreliable = syncState.IsSyncing || !syncState.LocalDataReady;
			mountedWithLocalDataReady = syncState.LocalDataReady;
			AwaitingReload = false;
		}

		private void OnSyncStateChanged()
		{
			if (syncState.IsSyncing)
			{
				// A new run supersedes any pending reload; the consumer's syncing state covers the
				// rendering, and the next completion can trigger a fresh reload.
				AwaitingReload = false;
				return;
			}

			// Both readiness transitions flip the source the sticky IDataScopeSelector pinned to at
			// startup, so both require the app-wide reload:
			//  - sync completed while the app mounted unreliably → re-decide to Local;
			//  - local data deleted while the app mounted ready → re-decide to Server (or gate).
			var syncCompletedNow = mountedWhileUnreliable && syncState.Phase == SyncPhase.Completed;
			var readinessLostNow = mountedWithLocalDataReady && !syncState.LocalDataReady && syncState.Phase == SyncPhase.Idle;

			if ((syncCompletedNow || readinessLostNow) && !AwaitingReload)
			{
				mountedWhileUnreliable = false;
				mountedWithLocalDataReady = false;
				AwaitingReload = true;

				_ = TriggerAppReloadAsync();
			}
		}

		private async Task TriggerAppReloadAsync()
		{
			try
			{
				await jsRuntime.InvokeVoidAsync("forceBlazorReload");
				// forceBlazorReload clears the caches and reloads, which restarts this app instance;
				// nothing renders afterwards. If it somehow resolves without restarting, AwaitingReload
				// stays set and consumers keep their refreshing state visible.
			}
			catch (Exception ex)
			{
				// The single failure-handling point for both consumers: keep AwaitingReload set so no
				// stale or partial snapshot can render (the consumer's refreshing state tells the user
				// to reload the page manually), and log once instead of diverging per consumer.
				logger.LogError(ex, "Failed to force the app reload after a data-readiness transition; staying in the refreshing state.");
			}
		}
	}
}