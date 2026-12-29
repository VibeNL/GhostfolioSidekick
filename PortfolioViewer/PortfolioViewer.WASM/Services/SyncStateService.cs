namespace GhostfolioSidekick.PortfolioViewer.WASM.Services
{
	/// <summary>
	/// Lifecycle phase of a portfolio sync run.
	/// </summary>
	public enum SyncPhase
	{
		Idle,
		Syncing,
		Completed,
		Failed
	}

	/// <summary>
	/// Singleton holding the global sync state for the WASM client. UI components subscribe to
	/// <see cref="OnChanged"/> to re-render. Progress-driven notifications are coalesced (via
	/// <see cref="ProgressRenderThrottler"/>) so rapid gRPC progress reports cannot cause render
	/// storms; phase transitions always emit an immediate event.
	/// </summary>
	public sealed class SyncStateService : IDisposable
	{
		private readonly ISyncTrackingService syncTrackingService;
		private readonly ProgressRenderThrottler progressThrottler;
		private readonly object syncRoot = new();

		/// <summary>
		/// Raised after any state change. Progress-driven raises are throttled to at most ~4/sec;
		/// phase transitions (start/complete/fail/dismiss/reset) always raise immediately.
		/// </summary>
		public event Action? OnChanged;

		public SyncStateService(ISyncTrackingService syncTrackingService)
		{
			this.syncTrackingService = syncTrackingService;
			progressThrottler = new ProgressRenderThrottler(() =>
			{
				RaiseChangedCore();
				return Task.CompletedTask;
			});
		}

		public bool IsSyncing { get; private set; }

		public SyncPhase Phase { get; private set; } = SyncPhase.Idle;

		public int ProgressPercent { get; private set; }

		public string CurrentAction { get; private set; } = string.Empty;

		/// <summary>True once a sync has ever completed in this browser (initialized from localStorage).</summary>
		public bool LocalDataReady { get; private set; }

		public DateTime? LastSyncCompletedAt { get; private set; }

		/// <summary>Session-only dismissal of the "not synced yet" banner.</summary>
		public bool BannerDismissed { get; private set; }

		/// <summary>Last sync error message, kept for UI display after a failed run.</summary>
		public string? LastError { get; private set; }

		/// <summary>Mirrors whether the wake lock is currently held by the orchestrator.</summary>
		public bool ScreenWakeLockActive { get; private set; }

		/// <summary>
		/// Best-effort startup initialization: reads the persisted last-sync marker so gated pages
		/// know whether local data is ready. Must never throw.
		/// </summary>
		public async Task InitializeAsync()
		{
			try
			{
				var lastSync = await syncTrackingService.GetLastSyncTimeAsync();
				if (lastSync.HasValue)
				{
					lock (syncRoot)
					{
						LocalDataReady = true;
						LastSyncCompletedAt = lastSync;
					}
				}
			}
			catch
			{
				// Best effort: LocalDataReady stays false and the user can sync from Home.
			}
		}

		public void StartSync(string initialAction)
		{
			lock (syncRoot)
			{
				IsSyncing = true;
				Phase = SyncPhase.Syncing;
				ProgressPercent = 0;
				CurrentAction = initialAction;
				LastError = null;
				ScreenWakeLockActive = false;
			}

			RaiseChangedImmediate();
		}

		/// <summary>
		/// Invalidates local-data readiness BEFORE the destructive write phase of a sync run: a full
		/// sync clears the SQLite tables before inserting replacement chunks and a partial sync deletes
		/// rows since the last sync, so a failure midway can leave an empty or partially repopulated
		/// database. While <see cref="IsSyncing"/> is true the readiness guards render their
		/// "Syncing..." state; <see cref="Complete"/> restores readiness only after the caller has
		/// re-persisted the last-sync marker (SyncOrchestrator persists it before calling Complete),
		/// and <see cref="Fail"/> keeps readiness downgraded so the guards show the not-synced gate
		/// (or the server banner) instead of exposing partial data.
		/// The persisted 'lastSyncTime' marker is deliberately NOT removed here: PortfolioClient reads
		/// it at run time to decide whether a partial sync is possible, so removing it up front would
		/// force every quick sync into a full sync. The marker is removed on failure instead (the
		/// orchestrator clears it before calling Fail), so a restart can never advertise readiness for
		/// a database that a failed run left empty or partial.
		/// </summary>
		public void BeginDestructiveSync()
		{
			bool changed;
			lock (syncRoot)
			{
				changed = LocalDataReady;
				LocalDataReady = false;
			}

			if (changed)
			{
				RaiseChangedImmediate();
			}
		}

		/// <summary>
		/// Reports sync progress. State is updated synchronously; the OnChanged event is coalesced
		/// so at most ~4 notifications per second reach subscribers.
		/// </summary>
		public void ReportProgress(string action, int percent)
		{
			lock (syncRoot)
			{
				CurrentAction = action;
				ProgressPercent = Math.Clamp(percent, 0, 100);
			}

			progressThrottler.Report();
		}

		public void SetWakeLockActive(bool active)
		{
			bool changed;
			lock (syncRoot)
			{
				changed = ScreenWakeLockActive != active;
				ScreenWakeLockActive = active;
			}

			if (changed)
			{
				RaiseChangedImmediate();
			}
		}

		/// <summary>
		/// Restores readiness after a successful run. The caller (SyncOrchestrator) must have
		/// re-persisted the last-sync marker BEFORE this call, so an in-session readiness claim and
		/// the persisted marker always agree after a restart.
		/// </summary>
		public void Complete(DateTime completedAt)
		{
			lock (syncRoot)
			{
				IsSyncing = false;
				Phase = SyncPhase.Completed;
				ProgressPercent = 100;
				CurrentAction = "Sync completed";
				LastSyncCompletedAt = completedAt;
				LocalDataReady = true;
				ScreenWakeLockActive = false;
			}

			RaiseChangedImmediate();
		}

		/// <summary>
		/// Records a failed run. A sync may have cleared or only partially repopulated the local
		/// tables before failing, so readiness is downgraded here (defensively — the orchestrator
		/// invalidates it via <see cref="BeginDestructiveSync"/> before the destructive writes and
		/// removes the persisted marker before this call): the readiness guards must show the
		/// not-synced gate (or the server banner) instead of exposing an empty or partial database.
		/// </summary>
		public void Fail(string error)
		{
			lock (syncRoot)
			{
				IsSyncing = false;
				Phase = SyncPhase.Failed;
				LastError = error;
				CurrentAction = "Sync failed";
				LocalDataReady = false;
				LastSyncCompletedAt = null;
				ScreenWakeLockActive = false;
			}

			RaiseChangedImmediate();
		}

		public void DismissBanner()
		{
			lock (syncRoot)
			{
				if (BannerDismissed)
				{
					return;
				}

				BannerDismissed = true;
			}

			RaiseChangedImmediate();
		}

		/// <summary>
		/// Resets all sync state after the user deleted the local data (LocalDataReady becomes false
		/// again, banner eligibility is restored).
		/// </summary>
		public void ResetAfterDataDeleted()
		{
			lock (syncRoot)
			{
				IsSyncing = false;
				Phase = SyncPhase.Idle;
				ProgressPercent = 0;
				CurrentAction = string.Empty;
				LocalDataReady = false;
				LastSyncCompletedAt = null;
				BannerDismissed = false;
				LastError = null;
				ScreenWakeLockActive = false;
			}

			RaiseChangedImmediate();
		}

		private void RaiseChangedCore()
		{
			RaiseChangedImmediate();
		}

		private void RaiseChangedImmediate()
		{
			Action? handler;
			lock (syncRoot)
			{
				handler = OnChanged;
			}

			handler?.Invoke();
		}

		public void Dispose()
		{
			progressThrottler.Dispose();
		}
	}
}