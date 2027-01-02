using AwesomeAssertions;
using GhostfolioSidekick.Database;
using GhostfolioSidekick.PortfolioViewer.WASM.Services.ServerData;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Moq;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;

namespace GhostfolioSidekick.PortfolioViewer.WASM.UnitTests.Services
{
	/// <summary>
	/// Focused tests for the one-request database-snapshot transfer and the local file swap. The HTTP
	/// boundary is stubbed with the responses the real ApiService produces for GET api/data/database:
	/// 200 + application/octet-stream carrying a GZIP body (the server does NOT set Content-Encoding, so
	/// the client must decompress explicitly), or bare error statuses with empty bodies. The SQLite
	/// payloads are real SQLite files and the validation step runs the real EF migration chain, so the
	/// staging, swap, migration and recovery logic is exercised end to end. On the host the .NET File API
	/// and SQLitePCLRaw see the same filesystem exactly like MEMFS does in the browser (rename/unlink
	/// syscalls), so the swap mechanism under test is the one that runs in the real browser runtime.
	/// </summary>
	public class DatabaseTransferServiceTests : IDisposable
	{
		private readonly string databasePath;
		private readonly string backupPath;
		private readonly string stagedPath;
		private readonly Mock<SqlitePersistence> persistence;

		public DatabaseTransferServiceTests()
		{
			databasePath = Path.Combine(Path.GetTempPath(), $"transfer-{Guid.NewGuid():N}.db");
			backupPath = databasePath + ".bak";
			stagedPath = databasePath + ".transfer";
			persistence = new Mock<SqlitePersistence>(Mock.Of<Microsoft.JSInterop.IJSRuntime>());
		}

		public void Dispose()
		{
			// The service's validation context (and any pooled connection the tests opened) keeps file
			// handles alive after dispose — clear the pool first or the deletes below fail on Windows.
			SqliteConnection.ClearAllPools();

			// Clean up every file the service may have created (also .bak/.transfer on failure paths).
			foreach (var path in new[] { databasePath, backupPath, stagedPath })
			{
				if (File.Exists(path))
				{
					File.Delete(path);
				}
			}
		}

		[Fact]
		public async Task TryTransferDatabaseAsync_OnSuccess_SwapsDatabase_AppliesMigrations_AndMirrorsToIndexedDb()
		{
			// Arrange — an existing local database plus a gzipped server snapshot.
			WriteOldDatabase();
			var snapshot = CreateSqliteSnapshot("ServerTable");
			var handler = new StubHandler(_ => OctetStreamGzipResponse(GzipCompress(snapshot)));
			var service = CreateService(handler, CreateFileBasedFactory(databasePath));

			// Act
			var result = await service.TryTransferDatabaseAsync(null, TestContext.Current.CancellationToken);

			// Assert — the snapshot replaced the old file and the backup is gone.
			result.Should().BeTrue();
			handler.LastRequest!.Method.Should().Be(HttpMethod.Get);
			handler.LastRequest.RequestUri!.AbsolutePath.Should().EndWith("api/data/database");
			TableExists(databasePath, "ServerTable").Should().BeTrue("the transferred snapshot must be the active database");
			TableExists(databasePath, "OldTable").Should().BeFalse("the old database must be fully replaced");
			File.Exists(backupPath).Should().BeFalse("the backup is dropped once the snapshot is validated");
			File.Exists(stagedPath).Should().BeFalse("the staging file is renamed into place");

			// The validation step ran the real EF migration chain against the swapped file: the snapshot
			// carries no migration history, so an applied history table proves pending migrations ran.
			TableExists(databasePath, "__EFMigrationsHistory").Should().BeTrue(
				"pending migrations must be applied client-side to an older snapshot");

			persistence.Verify(p => p.SaveChangesAsync(), Times.Once,
				"the new file must be mirrored to IndexedDB or the next app start would restore the old database");
		}

		[Fact]
		public async Task TryTransferDatabaseAsync_WithoutExistingDatabase_ReplacesFileWithoutBackup()
		{
			// Arrange — first run: no local database exists yet.
			var snapshot = CreateSqliteSnapshot("ServerTable");
			var handler = new StubHandler(_ => OctetStreamGzipResponse(GzipCompress(snapshot)));
			var service = CreateService(handler, CreateFileBasedFactory(databasePath));

			// Act
			var result = await service.TryTransferDatabaseAsync(null, TestContext.Current.CancellationToken);

			// Assert
			result.Should().BeTrue();
			TableExists(databasePath, "ServerTable").Should().BeTrue();
			File.Exists(backupPath).Should().BeFalse("there was no previous database to keep");
		}

		[Theory]
		[InlineData(HttpStatusCode.NotFound)]
		[InlineData(HttpStatusCode.InternalServerError)]
		public async Task TryTransferDatabaseAsync_OnErrorStatus_ReturnsFalse_AndLeavesDatabaseUntouched(HttpStatusCode status)
		{
			// Arrange — the real ApiService answers an unknown/unauthorized route with a bare error
			// status and an EMPTY body; the stub reproduces that shape (endpoint not yet deployed, or
			// the bearer token missing/invalid).
			WriteOldDatabase();
			var handler = new StubHandler(_ => new HttpResponseMessage(status)
			{
				Content = new ByteArrayContent(Array.Empty<byte>()),
			});
			var service = CreateService(handler, CreateFileBasedFactory(databasePath));

			// Act
			var result = await service.TryTransferDatabaseAsync(null, TestContext.Current.CancellationToken);

			// Assert — declined transfer: the caller falls back to row-sync against the untouched database.
			result.Should().BeFalse();
			TableExists(databasePath, "OldTable").Should().BeTrue("a declined transfer must never touch the local database");
			File.Exists(backupPath).Should().BeFalse();
			File.Exists(stagedPath).Should().BeFalse();
		}

		[Fact]
		public async Task TryTransferDatabaseAsync_OnNonGzipBody_ReturnsFalse_AndLeavesDatabaseUntouched()
		{
			// Arrange — a 200 whose body is not gzip (e.g. an HTML error page proxied as 200):
			// GZipStream must reject it and the partial staging file must be cleaned up.
			WriteOldDatabase();
			var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
			{
				Content = new ByteArrayContent("this is not a gzip stream"u8.ToArray())
				{
					Headers = { ContentType = new MediaTypeHeaderValue("application/octet-stream") },
				},
			});
			var service = CreateService(handler, CreateFileBasedFactory(databasePath));

			// Act
			var result = await service.TryTransferDatabaseAsync(null, TestContext.Current.CancellationToken);

			// Assert
			result.Should().BeFalse();
			TableExists(databasePath, "OldTable").Should().BeTrue("a corrupt payload must never touch the local database");
			File.Exists(stagedPath).Should().BeFalse("the partial staging file must be cleaned up");
			File.Exists(backupPath).Should().BeFalse();
		}

		[Fact]
		public async Task TryTransferDatabaseAsync_OnMigrationFailure_RestoresPreviousDatabase()
		{
			// Arrange — the snapshot downloads and swaps, but validation fails. EF surfaces migration
			// failures as exceptions from the context/migration run; the stub reproduces that shape.
			WriteOldDatabase();
			var snapshot = CreateSqliteSnapshot("ServerTable");
			var handler = new StubHandler(_ => OctetStreamGzipResponse(GzipCompress(snapshot)));
			var factory = new Mock<IDbContextFactory<DatabaseContext>>();
			factory.Setup(f => f.CreateDbContextAsync(It.IsAny<CancellationToken>()))
				.ThrowsAsync(new InvalidOperationException("migration exploded"));
			var service = CreateService(handler, factory.Object);

			// Act
			var result = await service.TryTransferDatabaseAsync(null, TestContext.Current.CancellationToken);

			// Assert — the previous database is restored so the row-sync fallback still works.
			result.Should().BeFalse("a failed validation must fall back to row-sync");
			TableExists(databasePath, "OldTable").Should().BeTrue("the previous database must be restored for the fallback");
			File.Exists(backupPath).Should().BeFalse("the restored backup is consumed");
		}

		[Fact]
		public async Task TryTransferDatabaseAsync_OnHttpClientTimeout_DeclinesWithoutWiping()
		{
			// Arrange — HttpClient surfaces a request timeout as a TaskCanceledException whose token was
			// NOT the caller's (handler timeout). This must decline gracefully: escalating into the
			// caller's wipe-and-retry would delete the local database on slow links — the exact scenario
			// this feature targets.
			WriteOldDatabase();
			var handler = new StubHandler(_ => throw new TaskCanceledException("request timed out"));
			var service = CreateService(handler, CreateFileBasedFactory(databasePath));

			// Act — a token that is never cancelled, so the timeout shape is unambiguous.
			using var neverCancelled = CancellationTokenSource.CreateLinkedTokenSource(CancellationToken.None);
			var result = await service.TryTransferDatabaseAsync(null, neverCancelled.Token);

			// Assert — declined transfer: the caller falls back to row-sync against the untouched database.
			result.Should().BeFalse("a timeout must decline so the caller falls back to row-sync");
			TableExists(databasePath, "OldTable").Should().BeTrue("a timeout must never touch the local database");
			File.Exists(backupPath).Should().BeFalse();
			File.Exists(stagedPath).Should().BeFalse();
		}

		[Fact]
		public async Task TryTransferDatabaseAsync_EmptySnapshotWithPopulatedLocalDatabase_DeclinesAndKeepsLocalData()
		{
			// Arrange — the stale/empty server-backup case: the local DB already holds real data, but the
			// snapshot the server would hand over is schema-only (no rows in any probed core table). A
			// schema-only SQLite file is still perfectly "valid", so the transfer must REFUSE to replace the
			// populated local DB — the old additive row-sync never removed existing local rows.
			await WritePopulatedLocalDatabaseAsync();
			var snapshot = CreateSqliteSnapshot("ServerTable");
			var handler = new StubHandler(_ => OctetStreamGzipResponse(GzipCompress(snapshot)));
			var service = CreateService(handler, CreateFileBasedFactory(databasePath));

			// Act
			var result = await service.TryTransferDatabaseAsync(null, TestContext.Current.CancellationToken);

			// Assert — declined: the previous database is restored and its data survives.
			result.Should().BeFalse("an empty snapshot must never replace a populated local database");
			CountInTable(databasePath, "Platforms").Should().Be(1, "the restored local database must keep its data");
			File.Exists(backupPath).Should().BeFalse("the restored backup is consumed");
			File.Exists(stagedPath).Should().BeFalse("the empty staging file is cleaned up");
		}

		private async Task WritePopulatedLocalDatabaseAsync()
		{
			// A realistic local DB: EF-migrated schema plus one row in a probed core table (Platforms).
			var options = new DbContextOptionsBuilder<DatabaseContext>()
				.UseSqlite($"Data Source={databasePath};Pooling=False")
				.Options;
			await using var context = new DatabaseContext(options);
			await context.Database.MigrateAsync(TestContext.Current.CancellationToken);
			context.Platforms.Add(new GhostfolioSidekick.Model.Accounts.Platform("LocalPlatform"));
			await context.SaveChangesAsync(TestContext.Current.CancellationToken);
		}

		private static int CountInTable(string path, string tableName)
		{
			using var connection = new SqliteConnection($"Data Source={path};Pooling=False");
			connection.Open();
			using var command = connection.CreateCommand();
			command.CommandText = $"SELECT COUNT(*) FROM [{tableName}]";
			return Convert.ToInt32(command.ExecuteScalar());
		}

		private void WriteOldDatabase()
		{
			using (var connection = new SqliteConnection($"Data Source={databasePath}"))
			{
				connection.Open();
				using var command = connection.CreateCommand();
				command.CommandText = "CREATE TABLE OldTable (Id TEXT NOT NULL)";
				command.ExecuteNonQuery();
				command.CommandText = "INSERT INTO OldTable (Id) VALUES ('old-row')";
				command.ExecuteNonQuery();
			}
		}

		private static bool TableExists(string path, string tableName)
		{
			using var connection = new SqliteConnection($"Data Source={path}");
			connection.Open();
			using var command = connection.CreateCommand();
			command.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name=@name";
			var parameter = command.CreateParameter();
			parameter.ParameterName = "@name";
			parameter.Value = tableName;
			command.Parameters.Add(parameter);
			return Convert.ToInt64(command.ExecuteScalar()) > 0;
		}

		private static byte[] CreateSqliteSnapshot(string tableName)
		{
			// A real SQLite file, so the gzip payload and the swap validation behave exactly like the
			// server's database file.
			var path = Path.Combine(Path.GetTempPath(), $"snapshot-{Guid.NewGuid():N}.db");
			try
			{
				using (var connection = new SqliteConnection($"Data Source={path};Pooling=False"))
				{
					connection.Open();
					using var command = connection.CreateCommand();
					command.CommandText = $"CREATE TABLE {tableName} (Id TEXT NOT NULL)";
					command.ExecuteNonQuery();
					command.CommandText = $"INSERT INTO {tableName} (Id) VALUES ('row-1')";
					command.ExecuteNonQuery();
				}

				return File.ReadAllBytes(path);
			}
			finally
			{
				File.Delete(path);
			}
		}

		private static byte[] GzipCompress(byte[] data)
		{
			using var stream = new MemoryStream();
			using (var gzip = new GZipStream(stream, CompressionMode.Compress, leaveOpen: true))
			{
				gzip.Write(data, 0, data.Length);
			}

			return stream.ToArray();
		}

		private DatabaseTransferService CreateService(HttpMessageHandler handler, IDbContextFactory<DatabaseContext> dbContextFactory)
		{
			var httpClient = new HttpClient(handler) { BaseAddress = new Uri("https://test.example.com") };
			return new DatabaseTransferService(
				httpClient,
				dbContextFactory,
				persistence.Object,
				Mock.Of<ILogger<DatabaseTransferService>>(),
				databasePath);
		}

		private static IDbContextFactory<DatabaseContext> CreateFileBasedFactory(string path)
		{
			// Real EF contexts against the swapped file: the validation step applies the real migration
			// chain to the transferred snapshot, exactly like the production factory does.
			var factory = new Mock<IDbContextFactory<DatabaseContext>>();
			factory.Setup(f => f.CreateDbContextAsync(It.IsAny<CancellationToken>()))
				.ReturnsAsync(() => new DatabaseContext(new DbContextOptionsBuilder<DatabaseContext>()
					.UseSqlite($"Data Source={path}")
					.Options));
			return factory.Object;
		}

		private static HttpResponseMessage OctetStreamGzipResponse(byte[] gzipBody)
		{
			return new HttpResponseMessage(HttpStatusCode.OK)
			{
				Content = new ByteArrayContent(gzipBody)
				{
					Headers = { ContentType = new MediaTypeHeaderValue("application/octet-stream") },
				},
			};
		}

		/// <summary>
		/// HTTP stub reproducing the transfer endpoint's real responses (see class comment). Captures the
		/// last request so tests can assert the endpoint and method.
		/// </summary>
		private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
		{
			public HttpRequestMessage? LastRequest { get; private set; }

			protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
			{
				LastRequest = request;
				return Task.FromResult(responder(request));
			}
		}
	}
}