using GhostfolioSidekick.PortfolioViewer.WASM.Clients;

namespace GhostfolioSidekick.PortfolioViewer.WASM.Services
{
	/// <summary>
	/// Singleton entry point that owns a portfolio sync run end to end: single-flight guard,
	/// wake-lock handling, progress mapping into <see cref="SyncStateService"/>, persistence of the
	/// last-sync marker and final state transitions.
	/// <see cref="PortfolioClient"/> is registered scoped, so it is resolved from a dedicated
	/// DI scope per sync run.
	/// </summary>
	public sealed class SyncOrchestrator(
		SyncStateService syncStateService,
		IWakeLockService wakeLockService,
		ISyncTrackingService syncTrackingService,
		IServiceScopeFactory serviceScopeFactory,
		ILogger<SyncOrchestrator> logger)
	{
		private int syncInProgress;

		/// <summary>
		/// Starts a portfolio sync. If a sync is already running this call is a no-op
		/// (single-flight), so callers anywhere in the app can request a sync safely.
		/// </summary>
		public async Task StartSyncAsync(bool forceFullSync = false)
		{
			if (Interlocked.CompareExchange(ref syncInProgress, 1, 0) != 0)
			{
				logger.LogInformation("Sync already in progress — ignoring duplicate sync request (forceFullSync={ForceFullSync}).", forceFullSync);
				return;
			}

			try
			{
				syncStateService.StartSync(forceFullSync ? "Starting full sync..." : "Starting sync...");

				try
				{
					var wakeLockRequested = await wakeLockService.RequestWakeLockAsync();
					syncStateService.SetWakeLockActive(wakeLockRequested);

					using var scope = serviceScopeFactory.CreateScope();
					var syncClient = scope.ServiceProvider.GetRequiredService<ISyncClient>();
					var progress = new Progress<(string action, int progress)>(update =>
						syncStateService.ReportProgress(update.action, update.progress));

					await syncClient.SyncPortfolio(progress, forceFullSync);

					// UTC: consumers compute elapsed time against DateTime.UtcNow (Home's "X ago" labels
					// and the Quick-Sync threshold). SyncTrackingService normalizes the persisted marker
					// back to UTC on read, so the in-session and post-reload paths agree.
					var completedAt = DateTime.UtcNow;
					await syncTrackingService.SetLastSyncTimeAsync(completedAt);
					syncStateService.Complete(completedAt);
				}
				catch (Exception ex)
				{
					logger.LogError(ex, "Portfolio sync failed: {Message}", ex.Message);
					syncStateService.Fail(ex.Message);
				}
				finally
				{
					try
					{
						await wakeLockService.ReleaseWakeLockAsync();
					}
					catch (Exception ex)
					{
						logger.LogWarning(ex, "Failed to release the wake lock after sync.");
					}

					syncStateService.SetWakeLockActive(false);
				}
			}
			finally
			{
				Interlocked.Exchange(ref syncInProgress, 0);
			}
		}

		/// <summary>
		/// Resets the global sync state after the local data was deleted and clears the persisted
		/// last-sync marker so the app boots back into the "not synced yet" state.
		/// </summary>
		public async Task NotifyDataDeletedAsync()
		{
			syncStateService.ResetAfterDataDeleted();
			await syncTrackingService.ClearSyncTimeAsync();
		}
	}
}