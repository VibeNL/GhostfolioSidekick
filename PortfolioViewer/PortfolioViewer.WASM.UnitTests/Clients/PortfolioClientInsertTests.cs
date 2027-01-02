using GhostfolioSidekick.Database;
using GhostfolioSidekick.Database.Repository;
using GhostfolioSidekick.PortfolioViewer.WASM.Clients;
using GhostfolioSidekick.PortfolioViewer.WASM.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Moq;

namespace GhostfolioSidekick.PortfolioViewer.WASM.UnitTests.Clients
{
	/// <summary>
	/// Focused tests for the batched insert path in <see cref="PortfolioClient"/> using a real
	/// in-memory SQLite database.
	/// </summary>
	public class PortfolioClientInsertTests : IDisposable
	{
		private readonly SqliteConnection _connection;
		private readonly DbContextOptions<DatabaseContext> _contextOptions;

		public PortfolioClientInsertTests()
		{
			// Create and open a connection. This creates the SQLite in-memory database, which will persist until the connection is closed.
			_connection = new SqliteConnection("Filename=:memory:");
			_connection.Open();

			_contextOptions = new DbContextOptionsBuilder<DatabaseContext>()
				.UseSqlite(_connection)
				.Options;

			using var context = new DatabaseContext(_contextOptions);
			context.Database.ExecuteSqlRaw("CREATE TABLE BatchTest (Id TEXT NOT NULL, Value TEXT NOT NULL)");
		}

		private static PortfolioClient CreateClient(DatabaseContext context)
		{
			var dbContextFactory = new Mock<IDbContextFactory<DatabaseContext>>();
			dbContextFactory.Setup(x => x.CreateDbContextAsync(It.IsAny<CancellationToken>()))
				.ReturnsAsync(context);

			return new PortfolioClient(
				new HttpClient { BaseAddress = new Uri("https://test.example.com") },
				new Mock<SqlitePersistence>(Mock.Of<Microsoft.JSInterop.IJSRuntime>()).Object,
				new Mock<ICurrencyExchange>().Object,
				dbContextFactory.Object,
				new Mock<ISyncTrackingService>().Object,
				TestSyncServices.DecliningDatabaseTransfer(),
				new Mock<ILogger<PortfolioClient>>().Object);
		}

		[Fact]
		public async Task RunInPragmaWindowAsync_ShouldRestoreDefaults_WhenWorkThrows()
		{
			// Arrange — a real in-memory SQLite database behind the client.
			await using var context = new DatabaseContext(_contextOptions);
			using var client = CreateClient(context);

			// Act — the work throws mid-window.
			await Assert.ThrowsAsync<InvalidOperationException>(() => client.RunInPragmaWindowAsync(
				context,
				() => throw new InvalidOperationException("sync failed mid-window"),
				CancellationToken.None,
				fullSync: true));

			// Assert — the finally block restored the unsafe pragmas to their defaults even though
			// the work threw (pooled connections would otherwise leak the state into later syncs).
			var connection = context.Database.GetDbConnection();
			if (connection.State != System.Data.ConnectionState.Open)
			{
				await connection.OpenAsync(TestContext.Current.CancellationToken);
			}

			using var cmd = connection.CreateCommand();
			cmd.CommandText = "PRAGMA foreign_keys;";
			Assert.Equal(1L, Convert.ToInt64(cmd.ExecuteScalar()!));

			cmd.CommandText = "PRAGMA synchronous;";
			Assert.Equal(2L, Convert.ToInt64(cmd.ExecuteScalar()!)); // FULL
		}

		[Fact]
		public void EnsureTableIsKnown_ShouldAcceptModelTables_AndRejectUnknownNames()
		{
			// Arrange — build the EF model's table-name whitelist (no database access needed).
			using var context = new DatabaseContext(_contextOptions);
			var knownTables = context.Model.GetEntityTypes()
				.Select(entityType => entityType.GetTableName())
				.OfType<string>()
				.ToHashSet(StringComparer.OrdinalIgnoreCase);

			// Act & Assert — legitimate model tables pass, case-insensitively (SQLite identifier rule).
			PortfolioClient.EnsureTableIsKnown("Accounts", knownTables);
			PortfolioClient.EnsureTableIsKnown("accounts", knownTables);

			// Unknown names (e.g. injection attempts via server sync metadata) are rejected before any
			// dynamic SQL is built for them.
			var ex = Assert.Throws<InvalidOperationException>(
				() => PortfolioClient.EnsureTableIsKnown("Evil; DROP TABLE Accounts; --", knownTables));
			Assert.Contains("Evil; DROP TABLE Accounts; --", ex.Message);
		}

		[Fact]
		public void CalculateRowsPerBatch_NarrowTable_UsesFullBatchSize()
		{
			// 2 columns × 500 rows = 1000 parameters, far below SQLITE_MAX_VARIABLE_NUMBER — the batch
			// size itself is the limit. This is the property the row-count test cannot see: a regression to
			// one-row-per-statement inserts would still insert all rows and pass that test.
			Assert.Equal(500, PortfolioClient.CalculateRowsPerBatch(columnCount: 2));
		}

		[Fact]
		public void CalculateRowsPerBatch_WideTable_ClampsBelowSqliteParameterLimit()
		{
			// 100 columns: 32766 / 100 = 327 rows keep the statement under SQLITE_MAX_VARIABLE_NUMBER.
			// A regression that ignored the clamp would build an over-limit statement that SQLite rejects.
			Assert.Equal(327, PortfolioClient.CalculateRowsPerBatch(columnCount: 100));

			// Boundary: exactly at the limit, rows × columns must not exceed 32766.
			var rows = PortfolioClient.CalculateRowsPerBatch(columnCount: 327);
			Assert.True(rows * 327 <= 32766, $"statement would use {rows * 327} parameters, exceeding SQLite's limit");
		}

		[Fact]
		public void CalculateRowsPerBatch_AlwaysAtLeastOneRow()
		{
			// Even a table with more columns than the parameter limit yields ≥1 row (never 0 → no infinite loop).
			Assert.Equal(1, PortfolioClient.CalculateRowsPerBatch(columnCount: 40000));
		}

		[Fact]
		public async Task InsertDataAsync_ShouldInsertAllRows_AcrossMultipleBatches()
		{
			// Arrange
			await using var context = new DatabaseContext(_contextOptions);
			using var client = CreateClient(context);
			var rows = Enumerable.Range(0, 1200)
				.Select(i => new Dictionary<string, object>
				{
					["Id"] = $"id-{i}",
					["Value"] = $"value-{i}",
				})
				.ToList();

			// Act
			await client.InsertDataAsync(context, "BatchTest", rows, TestContext.Current.CancellationToken);

			// Assert
			var rowCount = await context.Database.SqlQueryRaw<long>("SELECT COUNT(*) AS Value FROM BatchTest").FirstAsync(TestContext.Current.CancellationToken);
			Assert.Equal(1200, rowCount);

			var firstValue = await context.Database.SqlQueryRaw<string>("SELECT Value AS Value FROM BatchTest WHERE Id = 'id-0'").FirstAsync(TestContext.Current.CancellationToken);
			var lastValue = await context.Database.SqlQueryRaw<string>("SELECT Value AS Value FROM BatchTest WHERE Id = 'id-1199'").FirstAsync(TestContext.Current.CancellationToken);
			Assert.Equal("value-0", firstValue);
			Assert.Equal("value-1199", lastValue);
		}

		[Fact]
		public async Task InsertDataAsync_ShouldConvertNullValuesToEmptyStrings()
		{
			// Arrange
			await using var context = new DatabaseContext(_contextOptions);
			using var client = CreateClient(context);
			var rows = new List<Dictionary<string, object>>
			{
				new() { ["Id"] = "id-1", ["Value"] = null! },
			};

			// Act
			await client.InsertDataAsync(context, "BatchTest", rows, TestContext.Current.CancellationToken);

			// Assert - null is stored as empty string (NOT NULL safety), not as NULL
			var value = await context.Database.SqlQueryRaw<string>("SELECT Value AS Value FROM BatchTest WHERE Id = 'id-1'").FirstAsync(TestContext.Current.CancellationToken);
			Assert.Equal(string.Empty, value);
		}

		[Fact]
		public async Task InsertDataAsync_ShouldThrowInvalidOperationException_OnSchemaMismatch()
		{
			// Arrange
			await using var context = new DatabaseContext(_contextOptions);
			using var client = CreateClient(context);
			var rows = new List<Dictionary<string, object>>
			{
				new() { ["Id"] = "id-1", ["MissingColumn"] = "x" },
			};

			// Act & Assert
			await Assert.ThrowsAsync<InvalidOperationException>(
				() => client.InsertDataAsync(context, "BatchTest", rows, TestContext.Current.CancellationToken));
		}

		[Fact]
		public async Task InsertDataAsync_ShouldDoNothing_ForEmptyChunk()
		{
			// Arrange
			await using var context = new DatabaseContext(_contextOptions);
			using var client = CreateClient(context);

			// Act
			await client.InsertDataAsync(context, "BatchTest", [], TestContext.Current.CancellationToken);

			// Assert
			var rowCount = await context.Database.SqlQueryRaw<long>("SELECT COUNT(*) AS Value FROM BatchTest").FirstAsync(TestContext.Current.CancellationToken);
			Assert.Equal(0, rowCount);
		}

		public void Dispose()
		{
			_connection.Dispose();
			GC.SuppressFinalize(this);
		}
	}
}