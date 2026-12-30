using GhostfolioSidekick.Database;
using GhostfolioSidekick.Database.Repository;
using GhostfolioSidekick.PortfolioViewer.ApiService.Grpc;
using GhostfolioSidekick.PortfolioViewer.WASM.Services;
using Grpc.Net.Client;
using Grpc.Net.Client.Web;
using Microsoft.EntityFrameworkCore;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;

namespace GhostfolioSidekick.PortfolioViewer.WASM.Clients
{
	public class PortfolioClient(
		HttpClient httpClient,
		SqlitePersistence sqlitePersistence,
		ICurrencyExchange currencyExchange,
		IDbContextFactory<DatabaseContext> dbContextFactory,
		ISyncTrackingService syncTrackingService,
		ILogger<PortfolioClient> logger) : ISyncClient, IDisposable
	{
		private readonly string[] TablesToIgnore = ["sqlite_sequence", "__EFMigrationsHistory", "__EFMigrationsLock"];

		const int pageSize = 10_000;
		const int insertBatchSize = 500; // Number of rows per multi-row INSERT statement
		const int SqliteMaxVariableCount = 32_766; // SQLITE_MAX_VARIABLE_NUMBER
		const int PartialSyncBufferDays = 1; // Buffer to ensure we don't miss any data

		private GrpcChannel? _grpcChannel;
		private SyncService.SyncServiceClient? _grpcClient;
		private bool _disposed;

		public async Task SyncPortfolio(IProgress<(string action, int progress)>? progress, bool forceFullSync, CancellationToken cancellationToken = default)
		{
			await SyncPortfolioInternal(progress, forceFullSync, true, cancellationToken);
		}

		private async Task SyncPortfolioInternal(IProgress<(string action, int progress)>? progress, bool forceFullSync, bool allowRetry, CancellationToken cancellationToken)
		{
			try
			{
				await EnsureDatabaseUpToDate(progress, cancellationToken);
				var grpcClient = GetGrpcClient();

				// Check if we should do a partial sync (only if not forced to do full sync)
				if (!forceFullSync)
				{
					var lastSyncTime = await syncTrackingService.GetLastSyncTimeAsync();
					var hasEverSynced = await syncTrackingService.HasEverSyncedAsync();

					if (hasEverSynced && lastSyncTime.HasValue)
					{
						progress?.Report(("Checking for partial sync possibility...", 0));

						var partialSyncSuccess = await TryPartialSync(grpcClient, lastSyncTime.Value, progress, cancellationToken);
						if (partialSyncSuccess)
						{
							await ReloadCached();
							progress?.Report(("Partial sync completed successfully.", 100));
							return;
						}
						else
						{
							progress?.Report(("Partial sync not possible, falling back to full sync...", 0));
							logger.LogInformation("Partial sync failed or not beneficial, performing full sync");
						}
					}
				}
				else
				{
					logger.LogInformation("Full sync requested by user, skipping partial sync check");
					progress?.Report(("Performing full sync as requested...", 0));
				}

				await PerformFullSync(grpcClient, progress, cancellationToken);
				await ReloadCached();
			}
			catch (Exception ex)
			{
				logger.LogError(ex, "Error during portfolio sync: {Message}", ex.Message);
				progress?.Report(($"Error: {ex.Message}", 100));
				if (allowRetry)
				{
					progress?.Report(("Sync failed. Recreating database and retrying...", 0));
					await RecreateAndCleanupDatabaseAsync(progress, cancellationToken);
					await SyncPortfolioInternal(progress, true, false, cancellationToken);
				}
				else
				{
					throw;
				}
			}
		}

		private async Task EnsureDatabaseUpToDate(IProgress<(string action, int progress)>? progress, CancellationToken cancellationToken)
		{
			await using var databaseContext = await dbContextFactory.CreateDbContextAsync(cancellationToken);
			var pendingMigrations = await databaseContext.Database.GetPendingMigrationsAsync(cancellationToken: cancellationToken);
			var appliedMigrations = await databaseContext.Database.GetAppliedMigrationsAsync(cancellationToken: cancellationToken);

			logger.LogInformation("Applied migrations: {AppliedCount}, Pending migrations: {PendingCount}",
				appliedMigrations.Count(), pendingMigrations.Count());

			if (pendingMigrations.Any())
			{
				try
				{
					logger.LogInformation("Applying {Count} pending migrations: {Migrations}",
						pendingMigrations.Count(), string.Join(", ", pendingMigrations));
					progress?.Report(($"Applying {pendingMigrations.Count()} database migrations...", 0));

					await databaseContext.Database.MigrateAsync(cancellationToken: cancellationToken);
					logger.LogInformation("Migrations applied successfully");
				}
				catch (Exception ex)
				{
					logger.LogError(ex, "Failed to apply migrations, will recreate database");
					throw;
				}
			}

			try
			{
				await databaseContext.Database.CanConnectAsync(cancellationToken);
			}
			catch (Exception ex)
			{
				logger.LogError(ex, "Database connection failed after migration, will recreate database");
				throw;
			}
		}

		private async Task RecreateAndCleanupDatabaseAsync(IProgress<(string action, int progress)>? progress, CancellationToken cancellationToken)
		{
			progress?.Report(("Recreating database from scratch...", 0));
			try
			{
				try
				{
					await sqlitePersistence.ClearDatabaseFromIndexedDb();
				}
				catch (Exception clearEx)
				{
					logger.LogWarning(clearEx, "Failed to clear IndexedDB during database recreation");
				}

				using (var databaseContext = await dbContextFactory.CreateDbContextAsync(cancellationToken))
				{
					await databaseContext.Database.EnsureDeletedAsync(cancellationToken);
					await databaseContext.Database.MigrateAsync(cancellationToken: cancellationToken);
				}

				await syncTrackingService.ClearSyncTimeAsync();
				await currencyExchange.ClearCache();
				logger.LogInformation("Database recreated and cleaned up successfully");
			}
			catch (Exception ex)
			{
				logger.LogError(ex, "Error during database recreation and cleanup");
				throw;
			}
		}

		private async Task ReloadCached()
		{
			await currencyExchange.ClearCache();

			// Preloading all exchange rates can be slow. Run it in the background so it doesn't
			// block sync completion; CurrencyExchange falls back to an on-demand preload on cache miss.
			_ = PreloadExchangeRatesInBackground();
		}

		private async Task PreloadExchangeRatesInBackground()
		{
			try
			{
				await currencyExchange.PreloadAllExchangeRates();
			}
			catch (Exception ex)
			{
				logger.LogWarning(ex, "Background exchange rate preload failed");
			}
		}

		private async Task<bool> TryPartialSync(SyncService.SyncServiceClient grpcClient, DateTime lastSyncTime, IProgress<(string action, int progress)>? progress, CancellationToken cancellationToken)
		{
			try
			{
				// Add buffer days to ensure we don't miss any data
				var sinceDate = lastSyncTime.Date.AddDays(-PartialSyncBufferDays);
				// Use culture-invariant ISO 8601 date format consistently
				var sinceDateString = sinceDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

				progress?.Report(($"Checking data since {sinceDateString}...", 5));

				await using var databaseContext = await dbContextFactory.CreateDbContextAsync(cancellationToken);

				// Get all table names dynamically from the database
				var allTables = await GetDatabaseTablesAsync(databaseContext, cancellationToken);
				var tablesWithDateColumns = await GetTablesWithDateColumnsAsync(databaseContext, allTables, cancellationToken);
				var tablesWithoutDateColumns = allTables.Except(tablesWithDateColumns).ToList();

				// Get latest dates from server for tables with date columns
				var latestDatesResponse = await grpcClient.GetLatestDatesAsync(new GetLatestDatesRequest(), cancellationToken: cancellationToken);

				// Build a single list of all tables to sync, with a flag for date column and if partial sync is needed
				var tablesToSync = new List<(string TableName, bool HasDateColumn, bool DoPartialSync)>();

				foreach (var table in tablesWithDateColumns)
				{
					bool doPartial = false;
					if (latestDatesResponse.LatestDates.TryGetValue(table, out string? latestDateStr)
						&& DateTime.TryParseExact(latestDateStr, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var latestDate)
						&& latestDate >= sinceDate)
					{
						doPartial = true;
					}
					tablesToSync.Add((table, true, doPartial));
				}

				foreach (var table in tablesWithoutDateColumns)
				{
					tablesToSync.Add((table, false, false));
				}

				// Only sync tables that need partial or full sync
				var tablesToActuallySync = tablesToSync.Where(t => (t.HasDateColumn && t.DoPartialSync) || !t.HasDateColumn).OrderBy(t => t.TableName).ToList();

				if (tablesToActuallySync.Count == 0)
				{
					progress?.Report(("No new data found, sync complete.", 100));
					return true;
				}

				progress?.Report(($"Performing partial sync for {tablesToActuallySync.Count} tables since {sinceDateString}...", 10));

				// The per-table sync runs inside a SQLite performance pragma window: the defaults are
				// restored in a finally block even when a table sync fails (the catch below logs and
				// returns false — unsafe pragmas must not survive on the pooled connection).
				await RunInPragmaWindowAsync(databaseContext, async () =>
				{
					var totalProgress = 0;
					var progressStep = 80 / tablesToActuallySync.Count; // Reserve 20% for cleanup

					foreach (var (TableName, HasDateColumn, DoPartialSync) in tablesToActuallySync)
					{
						if (HasDateColumn && DoPartialSync)
						{
							progress?.Report(($"Syncing new data for table: {TableName}...", 10 + totalProgress));
							// Delete existing data since the sync date to avoid duplicates
							var deleteRecordsCount = await DeleteRecordsSinceDate(databaseContext, TableName, sinceDateString, cancellationToken);
							logger.LogInformation("Deleted {RecordCount} existing records from {TableName} since {SinceDate}", deleteRecordsCount, TableName, sinceDateString);
							// Sync new data with server-side currency conversion
							await SyncTableDataSince(grpcClient, databaseContext, TableName, sinceDateString, cancellationToken);
						}
						else
						{
							progress?.Report(($"Syncing all data for table: {TableName}...", 10 + totalProgress));
							// Clear all data for tables without date columns
							var deleteSql = $"DELETE FROM {TableName}"; // NOSONAR - TableName comes from the local sqlite_master schema (self-managed EF migrations); server-provided names are whitelist-validated in the full-sync path
							await databaseContext.ExecuteSqlRawAsync(deleteSql, cancellationToken);
							// Sync all data for this table
							await SyncTableDataFull(grpcClient, databaseContext, TableName, cancellationToken);
						}
						totalProgress += progressStep;
					}
				}, cancellationToken);

				await sqlitePersistence.SaveChangesAsync();

				logger.LogInformation("Partial sync completed successfully for {TableCount} tables: {Tables}",
					tablesToActuallySync.Count, string.Join(", ", tablesToActuallySync.Select(t => t.TableName)));
				return true;
			}
			catch (Exception ex)
			{
				logger.LogError(ex, "Partial sync failed: {Message}", ex.Message);
				return false;
			}
		}

		private async Task<List<string>> GetDatabaseTablesAsync(DatabaseContext databaseContext, CancellationToken cancellationToken)
		{
			var query = "SELECT name FROM sqlite_master WHERE type='table' AND name NOT IN (@ignore1, @ignore2, @ignore3)";

			using var connection = databaseContext.Database.GetDbConnection();
			await connection.OpenAsync(cancellationToken);
			using var command = connection.CreateCommand();
			command.CommandText = query;

			// Add parameters for tables to ignore using LINQ
			var parameters = TablesToIgnore.Select((ignore, index) =>
			{
				var param = command.CreateParameter();
				param.ParameterName = $"@ignore{index + 1}";
				param.Value = ignore;
				return param;
			}).ToArray();

			command.Parameters.AddRange(parameters);

			var tables = new List<string>();
			using var reader = await command.ExecuteReaderAsync(cancellationToken);
			while (await reader.ReadAsync(cancellationToken))
			{
				tables.Add(reader.GetString(0));
			}

			return tables;
		}

		private static async Task<List<string>> GetTablesWithDateColumnsAsync(DatabaseContext databaseContext, List<string> tables, CancellationToken cancellationToken)
		{
			var tablesWithDateColumns = new List<string>();

			using var connection = databaseContext.Database.GetDbConnection();
			await connection.OpenAsync(cancellationToken);

			foreach (var table in tables)
			{
				// Check if table has a "Date" column
				using var command = connection.CreateCommand();
				command.CommandText = $"PRAGMA table_info({table})";

				using var reader = await command.ExecuteReaderAsync(cancellationToken);
				while (await reader.ReadAsync(cancellationToken))
				{
					var columnName = reader.GetString(1); // Column name is at index 1
					if (string.Equals(columnName, "Date", StringComparison.OrdinalIgnoreCase))
					{
						tablesWithDateColumns.Add(table);
						break; // Found the Date column, no need to check further
					}
				}
			}

			return tablesWithDateColumns;
		}

		private static async Task<int> DeleteRecordsSinceDate(DatabaseContext databaseContext, string tableName, string sinceDateString, CancellationToken cancellationToken)
		{
			// Check if table has a Date column
			var hasDateColumn = await TableHasDateColumn(databaseContext, tableName, cancellationToken);
			if (!hasDateColumn)
			{
				return 0;
			}

			var deleteSql = $"DELETE FROM {tableName} WHERE Date >= @sinceDate"; // NOSONAR - tableName comes from the local sqlite_master schema (self-managed EF migrations)

			using var connection = databaseContext.Database.GetDbConnection();
			await connection.OpenAsync(cancellationToken);
			using var command = connection.CreateCommand();
			command.CommandText = deleteSql;

			var sinceDateParam = command.CreateParameter();
			sinceDateParam.ParameterName = "@sinceDate";
			sinceDateParam.Value = sinceDateString;
			command.Parameters.Add(sinceDateParam);

			return await command.ExecuteNonQueryAsync(cancellationToken);
		}

		private static async Task<bool> TableHasDateColumn(DatabaseContext databaseContext, string tableName, CancellationToken cancellationToken)
		{
			using var connection = databaseContext.Database.GetDbConnection();
			await connection.OpenAsync(cancellationToken);
			using var command = connection.CreateCommand();
			command.CommandText = $"PRAGMA table_info({tableName})";

			using var reader = await command.ExecuteReaderAsync(cancellationToken);
			while (await reader.ReadAsync(cancellationToken))
			{
				var columnName = reader.GetString(1); // Column name is at index 1
				if (string.Equals(columnName, "Date", StringComparison.OrdinalIgnoreCase))
				{
					return true;
				}
			}

			return false;
		}

		private async Task SyncTableDataFull(SyncService.SyncServiceClient grpcClient, DatabaseContext databaseContext, string tableName, CancellationToken cancellationToken)
		{
			await SyncChunksWithPrefetchAsync(
				FetchDataAsync(grpcClient, tableName, cancellationToken),
				(chunk, ct) => InsertDataAsync(databaseContext, tableName, chunk, ct),
				cancellationToken);
		}

		private async Task SyncTableDataSince(SyncService.SyncServiceClient grpcClient, DatabaseContext databaseContext, string tableName, string sinceDateString, CancellationToken cancellationToken)
		{
			await SyncChunksWithPrefetchAsync(
				FetchDataSinceAsync(grpcClient, tableName, sinceDateString, cancellationToken),
				(chunk, ct) => InsertDataAsync(databaseContext, tableName, chunk, ct),
				cancellationToken);
		}

		/// <summary>
		/// Processes each data chunk while prefetching the next chunk in the background (single-slot pipeline).
		/// On failure the in-flight fetch is cancelled and awaited (observing only its cancellation) BEFORE the
		/// enumerator is disposed, so disposal never races a pending MoveNextAsync — disposing an async iterator
		/// mid-flight throws (NotSupportedException), which would mask the original error.
		/// </summary>
		internal static async Task SyncChunksWithPrefetchAsync(
			IAsyncEnumerable<List<Dictionary<string, object>>> chunks,
			Func<List<Dictionary<string, object>>, CancellationToken, Task> processChunkAsync,
			CancellationToken cancellationToken)
		{
			// Linked source for the fetch side: the failure path cancels it to release a pending
			// MoveNextAsync without touching (or being touched by) the caller's token.
			using var fetchCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

			await using var enumerator = chunks.GetAsyncEnumerator(fetchCts.Token);

			// Fetch chunk N+1 while chunk N is being processed. Each task instance is consumed exactly once:
			// the fetch being awaited is never observed in the catch block, and the in-flight fetch is awaited
			// there only after cancellation (avoids double ValueTask consumption, S5034).
			var inFlightFetch = FetchNextChunkAsync(enumerator);

			try
			{
				while (true)
				{
					var fetchToAwait = inFlightFetch;
					inFlightFetch = Task.FromResult(false); // placeholder so the catch never re-consumes the awaited fetch

					if (!await fetchToAwait.ConfigureAwait(false))
					{
						break;
					}

					var chunk = enumerator.Current;
					inFlightFetch = FetchNextChunkAsync(enumerator);
					await processChunkAsync(chunk, cancellationToken).ConfigureAwait(false);
				}
			}
			catch
			{
				// Cancel the in-flight fetch and await it BEFORE disposal: the pending MoveNextAsync then
				// completes via cancellation instead of being disposed mid-flight (which would throw
				// NotSupportedException and mask the original error). Only cancellation/secondary faults are
				// swallowed; the original exception below still propagates via 'throw'.
				await fetchCts.CancelAsync();

				try
				{
					await inFlightFetch.ConfigureAwait(false);
				}
				catch (OperationCanceledException)
				{
					// Expected: the fetch was cancelled to unblock disposal.
				}
				catch
				{
					// A secondary fault from the fetch must not mask the original error.
				}

				throw;
			}
		}

		private static async Task<bool> FetchNextChunkAsync(IAsyncEnumerator<List<Dictionary<string, object>>> enumerator)
		{
			// Isolates the ValueTask consumption: the ValueTask from MoveNextAsync is awaited exactly once,
			// inside this method (S5034). Calling this method still starts the fetch immediately (the async
			// state machine runs synchronously up to the await), preserving the prefetch overlap.
			return await enumerator.MoveNextAsync().ConfigureAwait(false);
		}

		/// <summary>
		/// Rejects table names that are not part of the local EF model before they are interpolated into
		/// dynamic SQL. Keeps behavior for legitimate tables and blocks injection via unknown names.
		/// </summary>
		internal static void EnsureTableIsKnown(string tableName, IReadOnlySet<string> knownTableNames)
		{
			if (!knownTableNames.Contains(tableName))
			{
				throw new InvalidOperationException(
					$"Table '{tableName}' is not part of the local database model; refusing to execute dynamic SQL for it.");
			}
		}

		private async IAsyncEnumerable<List<Dictionary<string, object>>> FetchDataSinceAsync(SyncService.SyncServiceClient grpcClient, string tableName, string sinceDateString, [EnumeratorCancellation] CancellationToken cancellationToken)
		{
			int page = 1;
			bool hasMore = true;

			logger.LogInformation("Starting to fetch data for table: {TableName} since {SinceDate}", tableName, sinceDateString);

			while (hasMore)
			{
				logger.LogDebug("Fetching page {Page} for table {TableName} since {SinceDate} with page size {PageSize}", page, tableName, sinceDateString, pageSize);

				var request = new GetEntityDataSinceRequest
				{
					Entity = tableName,
					Page = page,
					PageSize = pageSize,
					SinceDate = sinceDateString,
				};

				using var call = grpcClient.GetEntityDataSince(request, cancellationToken: cancellationToken);

				bool receivedData = false;
				while (await call.ResponseStream.MoveNext(cancellationToken))
				{
					var response = call.ResponseStream.Current;
					receivedData = true;

					logger.LogDebug("Received {RecordCount} records for page {Page} of table {TableName}, HasMore: {HasMore}",
						response.Records.Count, page, tableName, response.HasMore);

					if (response.Records.Count == 0)
					{
						yield break;
					}

					// Convert gRPC response to the expected format with LINQ
					var data = response.Records.Select(record =>
						record.Fields.ToDictionary(field => field.Key, field => ConvertStringToValue(field.Value))
					).ToList();

					yield return data;

					// Check if there's more data based on the response
					hasMore = response.HasMore;
				}

				if (!receivedData)
				{
					logger.LogDebug("No data received for page {Page} of table {TableName} since {SinceDate}", page, tableName, sinceDateString);
					hasMore = false;
				}

				page++;
			}

			logger.LogInformation("Completed fetching data for table: {TableName} since {SinceDate}, total pages: {TotalPages}", tableName, sinceDateString, page - 1);
		}

		private async Task PerformFullSync(SyncService.SyncServiceClient grpcClient, IProgress<(string action, int progress)>? progress, CancellationToken cancellationToken)
		{
			// Step 1: Retrieve Table Names and Row Counts
			progress?.Report(("Retrieving table names and row counts...", 0));
			var tableNamesResponse = await grpcClient.GetTableNamesAsync(new GetTableNamesRequest(), cancellationToken: cancellationToken);
			var tableNames = tableNamesResponse.TableNames.ToList();
			var totalRows = tableNamesResponse.TotalRows.ToList();

			if (tableNames.Count == 0)
			{
				progress?.Report(("No tables found in the database.", 100));
				return;
			}

			var recordsWritten = 0;
			var totalRecordsToSync = totalRows.Sum();

			await using var databaseContext = await dbContextFactory.CreateDbContextAsync(cancellationToken);

			// Steps 2-3 run inside a SQLite performance pragma window: RunInPragmaWindowAsync sets the
			// perf pragmas and restores the defaults in a finally block, so a failed sync never leaves
			// constraints off or an exclusive lock on the connection (Microsoft.Data.Sqlite pools
			// connections and connection-level pragmas persist on pooled connections).
			await RunInPragmaWindowAsync(databaseContext, async () =>
			{
				// Step 2: Clear all non-ignored tables using LINQ
				var tablesToClear = tableNames.Zip(totalRows, (name, count) => new { Name = name, Count = count })
					.Where(t => !TablesToIgnore.Contains(t.Name));

				// Table names arrive from server sync metadata and are interpolated into dynamic SQL.
				// Whitelist them against the local EF model's table names so only known tables are ever
				// referenced (Sonar: dynamic-SQL/injection concern).
				var knownTableNames = databaseContext.Model.GetEntityTypes()
					.Select(entityType => entityType.GetTableName())
					.OfType<string>()
					.ToHashSet(StringComparer.OrdinalIgnoreCase);

				foreach (var table in tablesToClear)
				{
					EnsureTableIsKnown(table.Name, knownTableNames);
					progress?.Report(($"Clearing table: {table.Name} ({table.Count} rows)...", 0));
					var deleteSql = $"DELETE FROM {table.Name}"; // NOSONAR - table.Name is whitelist-validated against the EF model above
					await databaseContext.ExecuteSqlRawAsync(deleteSql, cancellationToken);
				}

				// Step 3: Sync Data for Each Table with server-side currency conversion
				var syncTables = tableNames.Zip(totalRows, (name, count) => new { Name = name, Count = count })
					.Where(t => !TablesToIgnore.Contains(t.Name))
					.OrderBy(t => t.Name);

				foreach (var table in syncTables)
				{
					var totalWrittenTable = 0;
					progress?.Report(($"Syncing data for table: {table.Name} ({table.Count} rows)...", CalculatePercentage(recordsWritten, totalRecordsToSync)));

					await SyncChunksWithPrefetchAsync(
						FetchDataAsync(grpcClient, table.Name, cancellationToken),
						async (dataChunk, ct) =>
						{
							progress?.Report(($"Inserting data into table: {table.Name} ({totalWrittenTable}/{table.Count})...", CalculatePercentage(recordsWritten, totalRecordsToSync)));
							await InsertDataAsync(databaseContext, table.Name, dataChunk, ct);
							totalWrittenTable += dataChunk.Count;
							recordsWritten += dataChunk.Count;
							progress?.Report(($"Inserted {totalWrittenTable}/{table.Count} records into table: {table.Name}...", CalculatePercentage(recordsWritten, totalRecordsToSync)));
						},
						cancellationToken);

					logger.LogInformation("Completed syncing table {TableName}: {ActualRows}/{ExpectedRows} records",
						table.Name, totalWrittenTable, table.Count);
				}
			}, cancellationToken, fullSync: true);

			await sqlitePersistence.SaveChangesAsync();

			progress?.Report(("Full sync completed successfully.", 100));
		}

		/// <summary>
	/// Runs <paramref name="work"/> inside a SQLite performance pragma window. The perf pragmas are
	/// set INSIDE the try and the defaults are restored in the finally block, so neither a failed
	/// setup (e.g. locking_mode=EXCLUSIVE hitting "database is locked") nor a failed work run ever
	/// leaves constraints off, synchronous=OFF, or an exclusive lock behind: Microsoft.Data.Sqlite
	/// pools connections and connection-level pragmas persist on pooled connections, so unsafe state
	/// would leak into later syncs on the same connection. Restoration is idempotent and its failures
	/// are logged, never thrown — they must not mask the original exception.
	/// </summary>
	internal async Task RunInPragmaWindowAsync(
		DatabaseContext databaseContext,
		Func<Task> work,
		CancellationToken cancellationToken,
		bool fullSync = false)
	{
		try
		{
			await databaseContext.ExecutePragma("PRAGMA foreign_keys=OFF;", cancellationToken);
			await databaseContext.ExecutePragma("PRAGMA synchronous=OFF;", cancellationToken);
			await databaseContext.ExecutePragma("PRAGMA journal_mode=MEMORY;", cancellationToken);

			if (fullSync)
			{
				await databaseContext.ExecutePragma("PRAGMA cache_size = -65536;", cancellationToken); // Negative values are KiB: 64 MiB regardless of page size, mobile-safe
				await databaseContext.ExecutePragma("PRAGMA locking_mode=EXCLUSIVE;", cancellationToken);
				await databaseContext.ExecutePragma("PRAGMA temp_store =MEMORY;", cancellationToken);
				await databaseContext.ExecutePragma("PRAGMA auto_vacuum=0;", cancellationToken);
			}

			await work();
		}
		finally
		{
			// CancellationToken.None: restoration is best-effort cleanup and must still run when the
			// caller cancelled the sync (a cancelled token would skip it and strand unsafe pragmas).
			try
			{
				await databaseContext.ExecutePragma("PRAGMA foreign_keys=ON;", CancellationToken.None);
				await databaseContext.ExecutePragma("PRAGMA synchronous=FULL;", CancellationToken.None);
				await databaseContext.ExecutePragma("PRAGMA journal_mode=DELETE;", CancellationToken.None);

				if (fullSync)
				{
					await databaseContext.ExecutePragma("PRAGMA locking_mode=NORMAL;", CancellationToken.None);
					await databaseContext.ExecutePragma("PRAGMA cache_size = -2000;", CancellationToken.None);
					await databaseContext.ExecutePragma("PRAGMA temp_store =DEFAULT;", CancellationToken.None);
					await databaseContext.ExecutePragma("PRAGMA auto_vacuum=FULL;", CancellationToken.None);
				}
			}
			catch (Exception ex)
			{
				logger.LogWarning(ex, "Failed to restore default SQLite pragmas after the sync pragma window");
			}
		}
	}

	private SyncService.SyncServiceClient GetGrpcClient()
		{
			if (_grpcClient != null)
			{
				return _grpcClient;
			}

			// Create gRPC channel for web - use the httpClient's base address but ensure it's absolute
			var baseAddress = httpClient.BaseAddress ?? throw new InvalidOperationException("HttpClient BaseAddress is not configured.");

			// For Blazor WASM, we need to use the actual HTTP URL, not the service discovery name
			var grpcAddress = baseAddress.ToString().TrimEnd('/');

			logger.LogInformation("Creating gRPC channel for address: {GrpcAddress}", grpcAddress);

			_grpcChannel = GrpcChannel.ForAddress(grpcAddress, new GrpcChannelOptions
			{
				HttpHandler = new GrpcWebHandler(GrpcWebMode.GrpcWeb, new HttpClientHandler()),
				MaxReceiveMessageSize = 100 * 1024 * 1024, // 100MB
				MaxSendMessageSize = 100 * 1024 * 1024, // 100MB
				ThrowOperationCanceledOnCancellation = true
			});

			_grpcClient = new SyncService.SyncServiceClient(_grpcChannel);
			return _grpcClient;
		}

		private async IAsyncEnumerable<List<Dictionary<string, object>>> FetchDataAsync(SyncService.SyncServiceClient grpcClient, string tableName, [EnumeratorCancellation] CancellationToken cancellationToken)
		{
			int page = 1;
			bool hasMore = true;

			logger.LogInformation("Starting to fetch data for table: {TableName}", tableName);

			while (hasMore)
			{
				logger.LogDebug("Fetching page {Page} for table {TableName} with page size {PageSize}", page, tableName, pageSize);

				var request = new GetEntityDataRequest
				{
					Entity = tableName,
					Page = page,
					PageSize = pageSize
				};

				using var call = grpcClient.GetEntityData(request, cancellationToken: cancellationToken);

				bool receivedData = false;
				while (await call.ResponseStream.MoveNext(cancellationToken))
				{
					var response = call.ResponseStream.Current;
					receivedData = true;

					logger.LogDebug("Received {RecordCount} records for page {Page} of table {TableName}, HasMore: {HasMore}",
						response.Records.Count, page, tableName, response.HasMore);

					if (response.Records.Count == 0)
					{
						yield break;
					}

					// Convert gRPC response to the expected format with LINQ
					var data = response.Records.Select(record =>
						record.Fields.ToDictionary(field => field.Key, field => ConvertStringToValue(field.Value))
					).ToList();

					yield return data;

					// Check if there's more data based on the response
					hasMore = response.HasMore;
				}

				if (!receivedData)
				{
					logger.LogDebug("No data received for page {Page} of table {TableName}", page, tableName);
					hasMore = false;
				}

				page++;
			}

			logger.LogInformation("Completed fetching data for table: {TableName}, total pages: {TotalPages}", tableName, page - 1);
		}

		private static readonly char[] _jsonStartChars = ['{', '['];

		[MethodImpl(MethodImplOptions.AggressiveInlining)]
		private static object ConvertStringToValue(string value)
		{
			// Handle null or empty strings - convert to appropriate type based on context
			if (string.IsNullOrEmpty(value))
				return string.Empty; // Convert null/empty to empty string instead of DBNull.Value

			// Fast path for common string values that don't need parsing
			if (value.Length > 0 && !char.IsDigit(value[0]) && value[0] != '-' && value[0] != '+' &&
				!_jsonStartChars.Contains(value[0]) && !value.Equals("true", StringComparison.OrdinalIgnoreCase) &&
				!value.Equals("false", StringComparison.OrdinalIgnoreCase))
			{
				return value;
			}

			// Fast boolean check
			if (value.Length <= 5)
			{
				if (value.Equals("true", StringComparison.OrdinalIgnoreCase))
					return true;
				if (value.Equals("false", StringComparison.OrdinalIgnoreCase))
					return false;
			}

			// Try numeric parsing with culture-invariant approach for better performance
			ReadOnlySpan<char> span = value.AsSpan();

			// Try long first (most common integer type)
			if (long.TryParse(span, NumberStyles.Integer, CultureInfo.InvariantCulture, out var longValue))
				return longValue;

			// Try double for decimal values
			if (double.TryParse(span, NumberStyles.Float, CultureInfo.InvariantCulture, out var doubleValue))
				return doubleValue;

			// Only try JSON parsing if it starts with { or [
			if (value.Length > 1 && _jsonStartChars.Contains(value[0]))
			{
				try
				{
					return JsonDocument.Parse(value).RootElement;
				}
				catch
				{
					// If it fails, just return as string
				}
			}

			return value;
		}

		[MethodImpl(MethodImplOptions.AggressiveInlining)]
		private static object? ConvertValueForParameter(object? value)
		{
			return value switch
			{
				JsonElement jsonElement => jsonElement.ValueKind switch
				{
					JsonValueKind.String => jsonElement.GetString(),
					JsonValueKind.Number => jsonElement.TryGetInt64(out var longValue) ? longValue : jsonElement.GetDouble(),
					JsonValueKind.True => true,
					JsonValueKind.False => false,
					JsonValueKind.Null => null,
					JsonValueKind.Object => JsonSerializer.Serialize(jsonElement),
					JsonValueKind.Array => JsonSerializer.Serialize(jsonElement),
					_ => throw new InvalidOperationException($"Unsupported JsonValueKind: {jsonElement.ValueKind}")
				},
				null => null,
				_ => value
			};
		}

		internal async Task InsertDataAsync(DatabaseContext databaseContext, string tableName, List<Dictionary<string, object>> dataChunk, CancellationToken cancellationToken)
		{
			// Early return if no data to insert
			if (dataChunk.Count == 0)
			{
				logger.LogInformation("No records to insert for table {TableName}", tableName);
				return;
			}

			try
			{
				var keys = dataChunk[0].Keys.ToArray();
				var columns = string.Join(", ", keys.Select(key => $"\"{key}\""));

				using var transaction = await databaseContext.Database.BeginTransactionAsync(cancellationToken);
				// Do not dispose the connection - it is owned by the DbContext.
				var connection = databaseContext.Database.GetDbConnection();
				using var command = connection.CreateCommand();

				// Insert in batches using multi-row VALUES statements to reduce per-row round trips.
				// Generated parameter names are alphanumeric ($p0, $p1, ...) because SQLite parameter
				// names are limited to alphanumeric tokens while column keys may contain other characters.
				// Cap rows per batch so the statement stays below SQLite's parameter limit
				// (SQLITE_MAX_VARIABLE_NUMBER = 32,766) for tables with many columns.
				var rowsPerBatch = Math.Max(1, Math.Min(insertBatchSize, SqliteMaxVariableCount / keys.Length));
				for (var batchStart = 0; batchStart < dataChunk.Count; batchStart += rowsPerBatch)
				{
					var batch = dataChunk.GetRange(batchStart, Math.Min(rowsPerBatch, dataChunk.Count - batchStart));

					var valueTuples = new string[batch.Count];
					var parameterIndex = 0;
					for (var rowIndex = 0; rowIndex < batch.Count; rowIndex++)
					{
						var placeholders = new string[keys.Length];
						for (var keyIndex = 0; keyIndex < keys.Length; keyIndex++)
						{
							placeholders[keyIndex] = $"$p{parameterIndex++}";
						}

						valueTuples[rowIndex] = $"({string.Join(", ", placeholders)})";
					}

					command.Parameters.Clear();
					// NOSONAR: only structural identifiers (table/column names from the trusted server sync stream) are interpolated;
					// every value is fully parameterized ($p0, $p1, ...) — no user-controlled data reaches the SQL text.
					command.CommandText = $"INSERT INTO \"{tableName}\" ({columns}) VALUES {string.Join(", ", valueTuples)}"; // NOSONAR

					parameterIndex = 0;
					foreach (var record in batch)
					{
						foreach (var key in keys)
						{
							var parameter = command.CreateParameter();
							parameter.ParameterName = $"$p{parameterIndex++}";
							object? parameterValue = ConvertValueForParameter(record[key]);
							// Ensure we never pass null to NOT NULL columns - use empty string instead
							parameter.Value = parameterValue ?? string.Empty;
							command.Parameters.Add(parameter);
						}
					}

					await command.ExecuteNonQueryAsync(cancellationToken);
				}

				await transaction.CommitAsync(cancellationToken);
			}
			catch (Microsoft.Data.Sqlite.SqliteException ex) when (ex.SqliteErrorCode == 1)
			{
				// SQLite Error 1 typically indicates schema mismatch (e.g., missing column)
				logger.LogError(ex, "Schema mismatch detected for table {TableName}. Database schema is out of sync. Columns in data: {Columns}",
					tableName, string.Join(", ", dataChunk[0].Keys));
				throw new InvalidOperationException(
					$"Database schema mismatch for table '{tableName}'. " +
					$"The database may need to be deleted and resynced. " +
					$"Expected columns: {string.Join(", ", dataChunk[0].Keys)}. " +
					$"Original error: {ex.Message}",
					ex);
			}
		}

		public static List<Dictionary<string, object>> DeserializeData(string jsonData)
		{
			if (string.IsNullOrEmpty(jsonData))
			{
				return [];
			}

			if (string.IsNullOrWhiteSpace(jsonData))
			{
				return [];
			}

			try
			{
				// Use JsonDocument for efficient parsing
				using var document = JsonDocument.Parse(jsonData);

				// Use LINQ to convert JSON to dictionary list
				var result = document.RootElement.EnumerateArray()
					.Select(element => element.EnumerateObject()
						.ToDictionary(
							property => property.Name,
							property => (object)(property.Value.ValueKind switch
							{
								JsonValueKind.String => property.Value.GetString() ?? string.Empty,
								JsonValueKind.Number => property.Value.TryGetInt64(out var longValue) ? longValue : property.Value.GetDouble(),
								JsonValueKind.True => true,
								JsonValueKind.False => false,
								JsonValueKind.Null => DBNull.Value,
								JsonValueKind.Object => property.Value.GetRawText(), // Serialize nested objects as JSON
								JsonValueKind.Array => property.Value.GetRawText(), // Serialize arrays as JSON
								_ => property.Value.GetRawText() // Fallback for unsupported types
							})
						)
					)
					.ToList();

				return result;
			}
			catch (JsonException ex)
			{
				// Log or handle JSON parsing errors if necessary
				throw new InvalidOperationException("Failed to deserialize JSON data.", ex);
			}
		}

		public async Task DeleteAllData(IProgress<(string action, int progress)> progress, CancellationToken cancellationToken = default)
		{
			try
			{
				progress?.Report(("Deleting all database data...", 10));
				logger.LogInformation("Starting database deletion");

				await using var databaseContext = await dbContextFactory.CreateDbContextAsync(cancellationToken);

				// Step 1: Delete the database file completely
				progress?.Report(("Deleting database file...", 30));
				await databaseContext.Database.EnsureDeletedAsync(cancellationToken);

				// Step 2: Recreate the database with migrations
				progress?.Report(("Recreating database structure...", 60));
				await databaseContext.Database.MigrateAsync(cancellationToken: cancellationToken);

				// Step 3: Clear sync tracking
				progress?.Report(("Clearing sync history...", 80));
				await syncTrackingService.ClearSyncTimeAsync();

				// Step 4: Clear IndexedDB storage
				progress?.Report(("Clearing browser storage...", 85));
				try
				{
					await sqlitePersistence.ClearDatabaseFromIndexedDb();
				}
				catch (Exception ex)
				{
					logger.LogWarning(ex, "Failed to clear IndexedDB storage, continuing with deletion");
				}

				// Step 5: Clear cache
				progress?.Report(("Clearing cache...", 90));
				await currencyExchange.ClearCache();

				progress?.Report(("Database deletion completed successfully.", 100));
				logger.LogInformation("Database deletion completed successfully");
			}
			catch (Exception ex)
			{
				logger.LogError(ex, "Error during database deletion: {Message}", ex.Message);
				progress?.Report(($"Error deleting database: {ex.Message}", 100));
				throw;
			}
		}

		public void Dispose()
		{
			Dispose(true);
			GC.SuppressFinalize(this);
		}

		protected virtual void Dispose(bool disposing)
		{
			if (!_disposed && disposing)
			{
				_grpcChannel?.Dispose();
				_disposed = true;
			}
		}

		private static int CalculatePercentage(long written, long total)
		{
			if (total == 0)
			{
				return 100; // Avoid division by zero
			}

			return (int)((double)written / total * 100);
		}

		public async Task SyncSingleTable(string tableName, IProgress<(string action, int progress)> progress, CancellationToken cancellationToken = default)
		{
			try
			{
				progress?.Report(($"Starting sync for table: {tableName}...", 10));

				var grpcClient = GetGrpcClient();

				await using var databaseContext = await dbContextFactory.CreateDbContextAsync(cancellationToken);

				// The clear + sync run inside a SQLite performance pragma window: the defaults are
				// restored in a finally block even when the sync fails (the catch below rethrows —
				// unsafe pragmas must not survive on the pooled connection).
				await RunInPragmaWindowAsync(databaseContext, async () =>
				{
					progress?.Report(($"Clearing existing data in table: {tableName}...", 20));

					// Clear existing data for the table
					var deleteSql = $"DELETE FROM {tableName}"; // NOSONAR - the only caller (TaskStatus) passes the hard-coded table name "TaskRuns"; no external input reaches this SQL
					await databaseContext.ExecuteSqlRawAsync(deleteSql, cancellationToken);

					progress?.Report(($"Fetching latest data for table: {tableName}...", 40));

					// Sync all data for this table
					await SyncChunksWithPrefetchAsync(
						FetchDataAsync(grpcClient, tableName, cancellationToken),
						async (dataChunk, ct) =>
						{
							progress?.Report(($"Inserting data into table: {tableName}...", 70));
							await InsertDataAsync(databaseContext, tableName, dataChunk, ct);
						},
						cancellationToken);

					progress?.Report(($"Finalizing sync for table: {tableName}...", 90));
				}, cancellationToken);

				await sqlitePersistence.SaveChangesAsync();

				progress?.Report(($"Sync completed for table: {tableName}.", 100));
				logger.LogInformation("Single table sync completed successfully for table: {TableName}", tableName);
			}
			catch (Exception ex)
			{
				logger.LogError(ex, "Error during single table sync for {TableName}: {Message}", tableName, ex.Message);
				progress?.Report(($"Error syncing table {tableName}: {ex.Message}", 100));
				throw;
			}
		}
	}
}
