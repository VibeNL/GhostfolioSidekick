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
		private readonly ILocalDataReadinessProbe localDataReadinessProbe;
		private readonly ProgressRenderThrottler progressThrottler;
		private readonly object syncRoot = new();

		/// <summary>
		/// Raised after any state change. Progress-driven raises are throttled to at most ~4/sec;
		/// phase transitions (start/complete/fail/dismiss/reset) always raise immediately.
		/// </summary>
		public event Action? OnChanged;

		public SyncStateService(ISyncTrackingService syncTrackingService, ILocalDataReadinessProbe localDataReadinessProbe)
		{
			this.syncTrackingService = syncTrackingService;
			this.localDataReadinessProbe = localDataReadinessProbe;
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
					// The marker (localStorage) and the database (IndexedDB) are persisted separately and
					// can desync: verify the local DB actually holds data before trusting the marker, else
					// clear it so the next sync is a full sync and the app falls back to server data.
					if (!await localDataReadinessProbe.HasSyncedDataAsync())
					{
						try
						{
							await syncTrackingService.ClearSyncTimeAsync();
						}
						catch
						{
							// Best effort: LocalDataReady stays false either way.
						}

						return;
					}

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
		/// tables before failing, so readiness is downgraded here and the persisted marker is removed
		/// before this call (SyncOrchestrator clears it in its catch block): the readiness guards must
		/// show the not-synced gate (or fall back to server data when the server is reachable) instead
		/// of exposing an empty or partial database.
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