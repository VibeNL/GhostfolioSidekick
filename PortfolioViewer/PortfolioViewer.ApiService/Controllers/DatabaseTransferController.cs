using GhostfolioSidekick.PortfolioViewer.ApiService.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using System.IO.Compression;
// Alias required: ControllerBase exposes a File(...) action-result method in this SDK, which shadows
// System.IO.File in member lookup (plain File.Exists binds to the method group → CS0119).
using IOFile = System.IO.File;

namespace GhostfolioSidekick.PortfolioViewer.ApiService.Controllers
{
	/// <summary>
	/// Whole-database transfer: serves the server's SQLite mirror as ONE GZIP-compressed download so the
	/// WASM client can replace its entire local database in a single request instead of hundreds of
	/// gRPC-Web row-sync round trips (too slow on mobile).
	///
	/// Route (contract with the WASM client — fixed, do not change):
	///   GET /api/data/database
	///   200 → Content-Type: application/octet-stream, body = GZIP-compressed SQLite file.
	///         NO Content-Encoding header is set: the client always decompresses explicitly with
	///         GZipStream; setting Content-Encoding risks browser auto-decompression double-handling.
	///   401 → unauthenticated (the shared DataApiAuth guard covers /api/data/* — see Program.cs).
	///   500 → snapshot failed (never leaks file paths).
	///   503 → transfer disabled via Features:DatabaseTransfer:Enabled=false, or NO candidate database
	///         file contains data (the client treats ANY non-success status as a decline).
	///
	/// Consistency: the snapshot is produced with Microsoft.Data.Sqlite's online-backup API — a
	/// consistent point-in-time copy of the database; the live file is NEVER copied while writes may
	/// be in flight. The snapshot is streamed from a temp file to the response (never buffered whole in
	/// memory — portfolios can be tens of MB) and deleted afterwards.
	///
	/// Source selection: the snapshot is taken from the first candidate file that exists AND holds at
	/// least one row in any of the four core tables (Holdings, Accounts, Platforms, SymbolProfiles):
	/// the backup replica (IConfigurationHelper.GetConnectionStringBackup) first, then the main
	/// database (IConfigurationHelper.GetConnectionString). The backup file can be stale or empty in
	/// real deployments (schema-only copy from the hourly CopyDatabaseTask that hasn't run yet, or a
	/// reset volume) — serving it would let a data-less snapshot wipe clients' good local databases,
	/// so the populated main file is served as a fallback (logged at Information: the anomaly ops needs
	/// to see), and the request is declined with 503 when neither candidate holds data.
	///
	/// Bearer-token protected via the DataApiAuth guard in Program.cs (path prefix /api/data).
	///
	/// Feature flag: <c>Features:DatabaseTransfer:Enabled</c> (default true). Set it to false to
	/// decline the transfer with 503 — the WASM client treats ANY non-success status as a decline
	/// and falls back to the gRPC row-based sync, so disabling this endpoint is a safe ops kill
	/// switch that never leaves clients without a sync path.
	/// </summary>
	[ApiController]
	[Route("api/data")]
	public class DatabaseTransferController : ControllerBase
	{
		private const int BufferSize = 64 * 1024;

		// Core tables probed by the server-side data check; kept in sync with the client-side guard
		// (DatabaseTransferService.BackupHasCoreData) and LocalDataReadinessProbe so a snapshot that
		// passes this check also passes the client's empty-snapshot guard and post-reload readiness probe.
		private static readonly string[] CoreTableNames = ["Holdings", "Accounts", "Platforms", "SymbolProfiles"];

		/// <summary>Configuration key that enables/disables the whole-database transfer endpoint. Defaults to enabled.</summary>
		public const string EnabledFeatureKey = "Features:DatabaseTransfer:Enabled";

		private readonly IConfigurationHelper _configurationHelper;
		private readonly IConfiguration _configuration;
		private readonly ILogger<DatabaseTransferController> _logger;

		public DatabaseTransferController(IConfigurationHelper configurationHelper, IConfiguration configuration, ILogger<DatabaseTransferController> logger)
		{
			_configurationHelper = configurationHelper;
			_configuration = configuration;
			_logger = logger;
		}

		/// <summary>Serves the whole SQLite database (backup replica, falling back to the main file) as a GZIP-compressed octet-stream download.</summary>
		[HttpGet("database")]
		public async Task DownloadDatabase(CancellationToken cancellationToken)
		{
			// Ops kill switch: explicitly disabled -> decline. 503 (Service Unavailable) is the
			// semantically correct decline; the client's fallback handles any non-success status.
			// Information (not Warning): a deliberate ops flag-off must not flood warning logs on
			// every client sync.
			if (!_configuration.GetValue(EnabledFeatureKey, true))
			{
				_logger.LogInformation("Whole-database transfer is disabled via '{FeatureKey}'; declining so clients fall back to row-based sync.", EnabledFeatureKey);
				Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
				return;
			}

			// Source selection: the snapshot must come from a file that actually holds data — the client
			// REPLACES its entire local mirror with whatever this response contains. Prefer the backup
			// replica; in real deployments it can be stale or empty (schema-only copy from the hourly
			// CopyDatabaseTask, or a reset volume), so fall back to the main database when the backup
			// holds no rows. A schema-only SQLite file is perfectly "valid", so existence alone is not
			// enough — probe the core tables for actual data.
			var backupPath = _configurationHelper.GetConnectionStringBackup();
			var mainPath = _configurationHelper.GetConnectionString();

			string? sourcePath;
			var fellBackToMain = false;

			if (IOFile.Exists(backupPath) && await HasCoreDataAsync(backupPath, cancellationToken))
			{
				sourcePath = backupPath;
			}
			else if (IOFile.Exists(mainPath) && await HasCoreDataAsync(mainPath, cancellationToken))
			{
				sourcePath = mainPath;
				fellBackToMain = true;
			}
			else
			{
				sourcePath = null;
			}

			if (sourcePath is null)
			{
				// Neither candidate holds data. 503 decline: the WASM client treats ANY non-success
				// status as a decline and keeps its local database (its own empty-snapshot guard in
				// DatabaseTransferService.ValidateAndMigrateAsync protects populated local DBs).
				_logger.LogWarning("Neither the backup nor the main database contains data; declining so clients keep their local data.");
				Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
				return;
			}

			if (fellBackToMain)
			{
				// Anomaly ops must see: the backup file is missing, unreadable, or empty (the hourly
				// CopyDatabaseTask is broken or stale), but real data still exists in the main database.
				_logger.LogInformation("Backup database is missing or has no data; serving the main database instead — the hourly CopyDatabaseTask may be stale or broken.");
			}

			var snapshotPath = Path.Combine(Path.GetTempPath(), $"ghostfolio_snapshot_{Guid.NewGuid():N}.db");

			try
			{
				await CreateSnapshotAsync(sourcePath, snapshotPath, cancellationToken);
			}
			catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
			{
				throw;
			}
			catch (Exception ex)
			{
				_logger.LogError(ex, "Failed to create a consistent snapshot of the database for the whole-database transfer endpoint.");
				Response.StatusCode = StatusCodes.Status500InternalServerError;
				return;
			}

			try
			{
				// Contract with the WASM client (fixed): raw GZIP bytes with an octet-stream content type and
				// NO Content-Encoding header — the client decompresses explicitly with GZipStream.
				Response.ContentType = "application/octet-stream";

				await using var snapshotStream = new FileStream(snapshotPath, FileMode.Open, FileAccess.Read, FileShare.Read, BufferSize, useAsync: true);

				// leaveOpen: the response body is owned by the server pipeline; disposing the GZipStream
				// flushes the gzip trailer into it without closing the response.
				await using var gzipStream = new GZipStream(Response.Body, CompressionLevel.Optimal, leaveOpen: true);
				await snapshotStream.CopyToAsync(gzipStream, BufferSize, cancellationToken);
			}
			catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
			{
				throw;
			}
			catch (Exception ex)
			{
				_logger.LogError(ex, "Failed to stream the database snapshot to the client.");

				// If the response has not started yet we can still answer a clean 500; once bytes are on
				// the wire the status cannot change — the client detects truncation via the GZIP trailer CRC.
				if (!Response.HasStarted)
				{
					Response.StatusCode = StatusCodes.Status500InternalServerError;
				}
			}
			finally
			{
				try
				{
					IOFile.Delete(snapshotPath);
				}
				catch (Exception ex)
				{
					_logger.LogWarning(ex, "Failed to delete the temporary database snapshot file.");
				}
			}
		}

		/// <summary>
		/// Probes whether a database file holds at least one row in any core table. Unreadable, corrupt,
		/// or not-yet-migrated files are treated as "no data" (warning logged) so the caller can move on
		/// to the next candidate source.
		/// </summary>
		private async Task<bool> HasCoreDataAsync(string databasePath, CancellationToken cancellationToken)
		{
			try
			{
				// Pooling=False so the file handle is released immediately on dispose — same as
				// CreateSnapshotAsync; the file must stay snapshotable/deletable afterwards.
				var connectionString = $"Data Source={databasePath};Pooling=False";

				await using var connection = new SqliteConnection(connectionString);
				await connection.OpenAsync(cancellationToken);

				foreach (var table in CoreTableNames)
				{
					await using var command = connection.CreateCommand();

					// Bounded wait: the main database is written by the live app exactly in the degraded
					// scenario where this probe runs; a SQLITE_BUSY retry storm (default 30s CommandTimeout)
					// would only delay the fallback on the mobile-perf path.
					command.CommandTimeout = 2;

					// Table names cannot be parameterized and must never be interpolated into SQL
					// (S2077): map each allowed name to a fixed literal query. Same pattern as the
					// client-side DatabaseTransferService.BackupHasCoreData.
					command.CommandText = table switch
					{
						"Holdings" => "SELECT 1 FROM [Holdings] LIMIT 1",
						"Accounts" => "SELECT 1 FROM [Accounts] LIMIT 1",
						"Platforms" => "SELECT 1 FROM [Platforms] LIMIT 1",
						"SymbolProfiles" => "SELECT 1 FROM [SymbolProfiles] LIMIT 1",
						_ => throw new InvalidOperationException($"Unknown core table '{table}'.")
					};

					if (await command.ExecuteScalarAsync(cancellationToken) is not null)
					{
						return true;
					}
				}

				return false;
			}
			catch (Exception ex) when (ex is not OperationCanceledException)
			{
				// Unreadable, corrupt, or differently-shaped file: nothing to serve from it — treat as
				// empty and let the caller try the next candidate source.
				_logger.LogWarning(ex, "Could not inspect a candidate database file for the whole-database transfer; treating it as containing no data.");
				return false;
			}
		}

		private static async Task CreateSnapshotAsync(string sourcePath, string snapshotPath, CancellationToken cancellationToken)
		{
			// Mirrors the proven BackupDatabase pattern from CopyDatabaseTask: SQLite's online-backup API
			// gives a consistent point-in-time copy even while the database is in use (never copy the live
			// file while writes may be in flight). Pooling=False so the file handles/locks are released
			// immediately on dispose — the temp snapshot must be deletable afterwards.
			var sourceConnectionString = $"Data Source={sourcePath};Pooling=False;Cache=Shared";
			var destinationConnectionString = $"Data Source={snapshotPath};Pooling=False;Cache=Private";

			// Disposal runs in reverse declaration order (destination first), mirroring CopyDatabaseTask.
			await using var source = new SqliteConnection(sourceConnectionString);
			await using var destination = new SqliteConnection(destinationConnectionString);

			await source.OpenAsync(cancellationToken);
			await destination.OpenAsync(cancellationToken);

			// Page-by-page copy of a local file — fast, and the synchronous call is acceptable here.
			source.BackupDatabase(destination);
		}
	}
}