using GhostfolioSidekick.Database;
using Microsoft.EntityFrameworkCore;

namespace GhostfolioSidekick.PortfolioViewer.WASM.Services
{
	/// <summary>
	/// Probes the local SQLite database to check whether it actually contains synced data. The
	/// last-sync marker (localStorage) and the database (IndexedDB) are persisted separately, so after
	/// a DB recreate/migration or an incomplete persistence write an EMPTY database can sit behind a
	/// "ready" marker — pages then render empty with no server fallback. Any DB failure counts as
	/// "not ready": an unusable database must never be treated as ready.
	/// <para>
	/// Trade-off: a server that genuinely has zero rows in all four probed tables would have its marker
	/// cleared on every startup (not-synced gate, full syncs each session). In practice SymbolProfiles is
	/// synced from server market data and is non-empty on any real Ghostfolio instance, so this is not
	/// reachable there.
	/// </para>
	/// </summary>
	public sealed class LocalDataReadinessProbe(
		IDbContextFactory<DatabaseContext> dbContextFactory,
		ILogger<LocalDataReadinessProbe> logger) : ILocalDataReadinessProbe
	{
		public async Task<bool> HasSyncedDataAsync(CancellationToken cancellationToken = default)
		{
			try
			{
				await using var dbContext = await dbContextFactory.CreateDbContextAsync(cancellationToken);
				return await dbContext.Holdings.AnyAsync(cancellationToken)
					|| await dbContext.Accounts.AnyAsync(cancellationToken)
					|| await dbContext.Platforms.AnyAsync(cancellationToken)
					|| await dbContext.SymbolProfiles.AnyAsync(cancellationToken);
			}
			catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
			{
				// A genuine caller cancellation is not a readiness failure — don't log it or swallow it.
				throw;
			}
			catch (Exception ex)
			{
				// Missing table/file, locked DB, migration failure: treat as "not ready", but keep the
				// cause visible for field diagnosis of marker/DB desync.
				logger.LogWarning(ex, "Local data readiness probe failed; treating the local database as not ready.");
				return false;
			}
		}
	}
}