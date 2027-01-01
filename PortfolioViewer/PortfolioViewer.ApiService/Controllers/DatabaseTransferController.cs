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
	///   503 → transfer disabled via Features:DatabaseTransfer:Enabled=false (client falls back to row sync).
	///
	/// Consistency: the snapshot is produced with Microsoft.Data.Sqlite's online-backup API — a
	/// consistent point-in-time copy of the database; the live file is NEVER copied while writes may
	/// be in flight. The snapshot is streamed from a temp file to the response (never buffered whole in
	/// memory — portfolios can be tens of MB) and deleted afterwards.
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

		/// <summary>Serves the whole SQLite database as a GZIP-compressed octet-stream download.</summary>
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

			var sourcePath = _configurationHelper.GetConnectionStringBackup();

			// Missing database = snapshot failure → 500. Never serve an empty file: the client REPLACES
			// its entire local mirror with whatever this response contains.
			if (!IOFile.Exists(sourcePath))
			{
				_logger.LogWarning("Database snapshot requested but the backup database file is missing.");
				Response.StatusCode = StatusCodes.Status500InternalServerError;
				return;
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