using GhostfolioSidekick.Database;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using System.IO.Compression;

namespace GhostfolioSidekick.PortfolioViewer.WASM.Services.ServerData
{
	/// <summary>
	/// One-request database-snapshot sync for slow mobile links: downloads the server's GZIP-compressed
	/// SQLite file (GET api/data/database) and swaps it into the local browser database file instead of
	/// performing hundreds of gRPC row-sync round trips. Uses the named "server-data" HttpClient — the
	/// same BaseAddress/bearer-token plumbing as the other /api/data/* calls.
	///
	/// Browser-runtime notes (Blazor WASM + Besql/SQLitePCLRaw):
	/// - The SQLite file lives in the Emscripten MEMFS at "/ghostfolio.db" and is mirrored into
	///   IndexedDB after changes (wwwroot/js/sqlite-persistence.js). .NET File APIs and SQLitePCLRaw
	///   operate on the same MEMFS, so staging + rename syscalls are the browser-safe swap mechanism.
	/// - The body is downloaded with ResponseHeadersRead and decompressed with GZipStream chunk by
	///   chunk into a staging file; the database is never buffered fully in memory. The server does NOT
	///   set Content-Encoding, so the explicit gzip decompression is mandatory.
	/// - Quiesce before the swap: SqliteConnection.ClearAllPools() closes idle pooled connections that
	///   would otherwise keep handles on the old file; stale -wal/-shm siblings of the old database are
	///   removed so old journal pages cannot be replayed into the new file. EF contexts created by this
	///   sync run are disposed before the swap; the validation context is created fresh afterwards.
	///   Contexts still alive in OTHER DI scopes keep handles on the renamed inode — harmless because
	///   sync completion triggers the app reload (ScopeTransitionReloader), so they are never reused.
	/// - Recovery: the old file is kept as "&lt;db&gt;.bak" until the swapped file passes client-side
	///   migration + connect validation; any failure restores it and returns false so the caller falls
	///   back to the gRPC row-sync path. On success the new file is mirrored to IndexedDB, otherwise the
	///   next app start would restore the old database over the snapshot.
	/// </summary>
	public sealed class DatabaseTransferService : IDatabaseTransferService
	{
		private const string DatabaseEndpoint = "api/data/database";
		private const int CopyBufferSize = 64 * 1024;
		private static readonly byte[] SqliteMagicHeader = "SQLite format 3\0"u8.ToArray();

		// Core tables the readiness probe (LocalDataReadinessProbe) checks; kept in sync so a transferred
		// DB that passes the empty-snapshot guard also passes the post-reload readiness probe.
		private static readonly string[] CoreTableNames = ["Holdings", "Accounts", "Platforms", "SymbolProfiles"];

		private readonly HttpClient httpClient;
		private readonly IDbContextFactory<DatabaseContext> dbContextFactory;
		private readonly SqlitePersistence sqlitePersistence;
		private readonly ILogger<DatabaseTransferService> logger;
		private readonly string databaseFileName;

		public DatabaseTransferService(
			HttpClient httpClient,
			IDbContextFactory<DatabaseContext> dbContextFactory,
			SqlitePersistence sqlitePersistence,
			ILogger<DatabaseTransferService> logger)
			: this(httpClient, dbContextFactory, sqlitePersistence, logger, DatabaseContext.DbFileName)
		{
		}

		internal DatabaseTransferService(
			HttpClient httpClient,
			IDbContextFactory<DatabaseContext> dbContextFactory,
			SqlitePersistence sqlitePersistence,
			ILogger<DatabaseTransferService> logger,
			string databaseFileName)
		{
			this.httpClient = httpClient;
			this.dbContextFactory = dbContextFactory;
			this.sqlitePersistence = sqlitePersistence;
			this.logger = logger;
			this.databaseFileName = databaseFileName;
		}

		public async Task<bool> TryTransferDatabaseAsync(IProgress<(string action, int progress)>? progress, CancellationToken cancellationToken)
		{
			var mainPath = databaseFileName;
			var backupPath = databaseFileName + ".bak";
			var stagedPath = databaseFileName + ".transfer";

			try
			{
				progress?.Report(("Downloading database snapshot...", 5));

				// Leftovers from an earlier run that died mid-transfer: a stale .transfer would break the
				// staging write and a stale .bak would be overwritten by the swap anyway.
				TryDeleteIfExists(backupPath);
				TryDeleteIfExists(stagedPath);

				using var response = await httpClient.GetAsync(DatabaseEndpoint, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
				if (!response.IsSuccessStatusCode)
				{
					logger.LogInformation(
						"Database snapshot endpoint returned {StatusCode}; falling back to row-based sync.",
						(int)response.StatusCode);
					return false;
				}

				await using var responseStream = await response.Content.ReadAsStreamAsync(cancellationToken);
				await using var gzipStream = new GZipStream(responseStream, CompressionMode.Decompress, leaveOpen: true);

				// Streamed end to end: decompressed chunks go straight to the staging file — the database
				// is never held fully in memory (mobile-safe).
				await using (var fileStream = new FileStream(stagedPath, FileMode.Create, FileAccess.Write, FileShare.None, CopyBufferSize, useAsync: true))
				{
					await gzipStream.CopyToAsync(fileStream, CopyBufferSize, cancellationToken);
				}

				// Cheap guard against a non-database body (e.g. an HTML error page proxied as 200).
				ValidateSqliteHeader(stagedPath);

				progress?.Report(("Applying database snapshot...", 50));

				// Quiesce: close idle pooled SQLite handles so no writer survives on the old file.
				SqliteConnection.ClearAllPools();
				SwapIntoPlace(mainPath, backupPath, stagedPath);

				progress?.Report(("Validating transferred database...", 80));

				try
				{
					await ValidateAndMigrateAsync(backupPath, cancellationToken);
				}
				catch (Exception ex)
				{
					logger.LogWarning(ex, "Transferred database failed validation; restoring the previous database.");
					RestoreBackup(mainPath, backupPath);
					return false;
				}

				// Mirror the new file into IndexedDB BEFORE consuming the backup: if mirroring fails the
				// outer catch can still restore the previous database (decline → row-sync re-mirrors at
				// its end), keeping the failure fully recoverable.
				await sqlitePersistence.SaveChangesAsync();

				// The old file is no longer needed: the snapshot passed migration + connect validation
				// and is safely mirrored.
				TryDeleteIfExists(backupPath);

				logger.LogInformation("Database snapshot transfer completed.");
				return true;
			}
			catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
			{
				// HttpClient/handler TIMEOUT (the caller's token was NOT cancelled): decline gracefully so
				// the caller falls back to row-sync. Letting this escape would land in
				// SyncPortfolioInternal's catch → RecreateAndCleanupDatabaseAsync (wipe + retry) —
				// destructive on exactly the slow-mobile links this feature targets (default client
				// timeout 100s; a tens-of-MB snapshot on a poor link can exceed it).
				logger.LogInformation(ex, "Database snapshot transfer timed out; falling back to row-based sync.");
				RestoreBackup(mainPath, backupPath);
				TryDeleteIfExists(stagedPath);
				return false;
			}
			catch (Exception ex) when (ex is not OperationCanceledException)
			{
				// Any transport/payload/swap failure: restore the previous database (if the swap had
				// started) and let the caller fall back to the gRPC row-based sync.
				logger.LogInformation(ex, "Database snapshot transfer failed; falling back to row-based sync.");
				RestoreBackup(mainPath, backupPath);
				TryDeleteIfExists(stagedPath);
				return false;
			}
		}

		private async Task ValidateAndMigrateAsync(string backupPath, CancellationToken cancellationToken)
		{
			// Schema safety: server and client share the Database project's migrations. An older snapshot
			// gets its pending migrations applied client-side before it is accepted. The context is
			// created fresh AFTER the swap and disposed here, so no connection outlives the file.
			await using var context = await dbContextFactory.CreateDbContextAsync(cancellationToken);

			var pendingMigrations = await context.Database.GetPendingMigrationsAsync(cancellationToken: cancellationToken);
			if (pendingMigrations.Any())
			{
				logger.LogInformation("Applying {Count} pending migrations to the transferred database.", pendingMigrations.Count());
				await context.Database.MigrateAsync(cancellationToken: cancellationToken);
			}

			if (!await context.Database.CanConnectAsync(cancellationToken))
			{
				throw new InvalidOperationException("The transferred database is not reachable after migration.");
			}

			// Destructive-replace guard: never overwrite a POPULATED local database with an EMPTY snapshot.
			// The server's backup file can be stale or empty (e.g. the hourly copy hasn't run yet, or the
			// data volume was reset) — a schema-only SQLite file is still perfectly "valid", so without this
			// check a good local DB would be wiped and the UI would end up empty after the reload. The old
			// additive row-sync never removed existing local rows, so this preserves that safety property.
			// Same four probed tables as LocalDataReadinessProbe, so a transferred DB that passes this check
			// also passes the post-reload readiness probe.
			if (!await HasAnyCoreDataAsync(context, cancellationToken) && BackupHasCoreData(backupPath))
			{
				throw new InvalidOperationException(
					"The transferred snapshot is empty while the local database holds data; refusing to replace it.");
			}
		}

		private static async Task<bool> HasAnyCoreDataAsync(DatabaseContext context, CancellationToken cancellationToken)
		{
			return await context.Holdings.AnyAsync(cancellationToken)
				|| await context.Accounts.AnyAsync(cancellationToken)
				|| await context.Platforms.AnyAsync(cancellationToken)
				|| await context.SymbolProfiles.AnyAsync(cancellationToken);
		}

		private bool BackupHasCoreData(string backupPath)
		{
			if (!File.Exists(backupPath))
			{
				// First sync: there is no previous database to protect.
				return false;
			}

			try
			{
				using var connection = new SqliteConnection($"Data Source={backupPath};Pooling=False");
				connection.Open();

				foreach (var table in CoreTableNames)
				{
					using var command = connection.CreateCommand();

					// Table names cannot be parameterized, and interpolating them is flagged as SQL
					// injection — map each allowed table to a fixed literal query instead (no formatting).
					command.CommandText = table switch
					{
						"Holdings" => "SELECT 1 FROM [Holdings] LIMIT 1",
						"Accounts" => "SELECT 1 FROM [Accounts] LIMIT 1",
						"Platforms" => "SELECT 1 FROM [Platforms] LIMIT 1",
						"SymbolProfiles" => "SELECT 1 FROM [SymbolProfiles] LIMIT 1",
						_ => throw new InvalidOperationException($"Unknown core table '{table}'.")
					};
					if (command.ExecuteScalar() is not null)
					{
						return true;
					}
				}

				return false;
			}
			catch (Exception ex)
			{
				// An unreadable or differently-shaped previous database has nothing we can protect —
				// treat it as empty so a first/partial sync can still proceed.
				logger.LogWarning(ex, "Could not inspect the previous local database; treating it as empty.");
				return false;
			}
		}

		private void SwapIntoPlace(string mainPath, string backupPath, string stagedPath)
		{
			// Recovery path: keep the old database under a backup name until the snapshot passes
			// validation; RestoreBackup puts it back on any failure.
			if (File.Exists(mainPath))
			{
				File.Move(mainPath, backupPath);
			}

			// Stale WAL/SHM siblings belong to the OLD database; leaving them next to the new file would
			// let SQLite replay old journal pages into it. The app runs journal_mode=DELETE, so they
			// normally do not exist — removal is cheap insurance.
			TryDeleteIfExists(mainPath + "-wal");
			TryDeleteIfExists(mainPath + "-shm");

			File.Move(stagedPath, mainPath);
		}

		private void RestoreBackup(string mainPath, string backupPath)
		{
			// Best-effort: the interface contract is "never throws" — a failing restore (e.g. a pooled
			// handle blocking the delete on some hosts) must not escape to the caller's wipe-and-retry.
			try
			{
				if (!File.Exists(backupPath))
				{
					// The swap never started (or already completed and consumed the backup): the main file
					// is untouched or valid.
					return;
				}

				// Release pooled handles BEFORE deleting: the failed validation opened a (pooled) connection
				// to the snapshot now sitting at mainPath. On Windows that handle blocks File.Delete, which
				// would leave the bad snapshot in place — the exact empty-database outcome this guard must
				// prevent. ClearAllPools closes the idle pooled connection so the delete can proceed.
				SqliteConnection.ClearAllPools();

				if (File.Exists(mainPath))
				{
					File.Delete(mainPath);
				}

				File.Move(backupPath, mainPath);
			}
			catch (Exception ex)
			{
				logger.LogWarning(ex, "Could not restore the previous database after a failed transfer.");
			}
			finally
			{
				// Any remaining pooled connections point at the (now unlinked) snapshot inode; clear them
				// so the row-sync fallback never writes into an orphan.
				SqliteConnection.ClearAllPools();
			}
		}

		private static void ValidateSqliteHeader(string path)
		{
			using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
			if (stream.Length < SqliteMagicHeader.Length)
			{
				throw new InvalidDataException("The downloaded snapshot is too small to be a SQLite database.");
			}

			var header = new byte[SqliteMagicHeader.Length];
			stream.ReadExactly(header);
			if (!header.AsSpan().SequenceEqual(SqliteMagicHeader))
			{
				throw new InvalidDataException("The downloaded snapshot is not a SQLite database file.");
			}
		}

		private void TryDeleteIfExists(string path)
		{
			try
			{
				if (File.Exists(path))
				{
					File.Delete(path);
				}
			}
			catch (Exception ex)
			{
				// Best-effort cleanup: never mask the transfer result.
				logger.LogWarning(ex, "Could not delete '{Path}'.", path);
			}
		}
	}
}