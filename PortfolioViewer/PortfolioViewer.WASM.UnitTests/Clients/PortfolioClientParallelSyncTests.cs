using GhostfolioSidekick.Database;
using GhostfolioSidekick.Database.Repository;
using GhostfolioSidekick.PortfolioViewer.WASM.Clients;
using GhostfolioSidekick.PortfolioViewer.WASM.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Moq;
using System.Collections.Concurrent;
using System.Runtime.CompilerServices;

namespace GhostfolioSidekick.PortfolioViewer.WASM.UnitTests.Clients
{
	/// <summary>
	/// Focused tests for the bounded-parallel table sync used by the full-sync pipeline
	/// (<see cref="PortfolioClient.SyncTablesInParallelAsync"/>): exact row counts across tables,
	/// fetch/insert overlap with serialized inserts, bounded concurrency, and failure semantics
	/// (the first real exception surfaces; siblings abort via the shared linked cancellation).
	/// Uses the same in-memory SQLite harness as <see cref="PortfolioClientInsertTests"/>.
	/// </summary>
	public class PortfolioClientParallelSyncTests : IDisposable
	{
		private readonly SqliteConnection _connection;
		private readonly DbContextOptions<DatabaseContext> _contextOptions;
		private int _fetchStartCount;

		public PortfolioClientParallelSyncTests()
		{
			// Create and open a connection. This creates the SQLite in-memory database, which will persist until the connection is closed.
			_connection = new SqliteConnection("Filename=:memory:");
			_connection.Open();

			_contextOptions = new DbContextOptionsBuilder<DatabaseContext>()
				.UseSqlite(_connection)
				.Options;

			using var context = new DatabaseContext(_contextOptions);
			context.Database.ExecuteSqlRaw("CREATE TABLE ParallelSyncA (Id TEXT NOT NULL, Value TEXT NOT NULL)");
			context.Database.ExecuteSqlRaw("CREATE TABLE ParallelSyncB (Id TEXT NOT NULL, Value TEXT NOT NULL)");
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

		private static List<Dictionary<string, object>> Row(string id, string value) =>
			[new() { ["Id"] = id, ["Value"] = value }];

		private static async IAsyncEnumerable<List<Dictionary<string, object>>> Chunks(params List<Dictionary<string, object>>[] chunks)
		{
			foreach (var chunk in chunks)
			{
				yield return chunk;
			}
		}

		[Fact]
		public async Task SyncTablesInParallel_ShouldInsertAllRows_ExactCountsPerTable()
		{
			// Arrange — two real tables behind the shared DatabaseContext; the fetch delegates serve
			// canned chunks instead of gRPC.
			await using var context = new DatabaseContext(_contextOptions);
			using var client = CreateClient(context);

			var tables = new List<(string TableName, long ExpectedRows)>
			{
				("ParallelSyncA", 3),
				("ParallelSyncB", 2),
			};

			// Act
			var written = await client.SyncTablesInParallelAsync(
				tables,
				(name, _) => name == "ParallelSyncA"
					? Chunks(Row("a1", "v1"), Row("a2", "v2"), Row("a3", "v3"))
					: Chunks(Row("b1", "w1"), Row("b2", "w2")),
				(tableName, chunk, ct) => client.InsertDataAsync(context, tableName, chunk, ct),
				progress: null,
				totalRecordsToSync: 5,
				cancellationToken: TestContext.Current.CancellationToken);

			// Assert — every row landed in its own table, no corruption across the parallel path.
			var countA = await context.Database.SqlQueryRaw<long>("SELECT COUNT(*) AS Value FROM ParallelSyncA").FirstAsync(TestContext.Current.CancellationToken);
			var countB = await context.Database.SqlQueryRaw<long>("SELECT COUNT(*) AS Value FROM ParallelSyncB").FirstAsync(TestContext.Current.CancellationToken);
			Assert.Equal(3, countA);
			Assert.Equal(2, countB);
			Assert.Equal(5, written);

			var value = await context.Database.SqlQueryRaw<string>("SELECT Value AS Value FROM ParallelSyncA WHERE Id = 'a1'").FirstAsync(TestContext.Current.CancellationToken);
			Assert.Equal("v1", value);

			var lastB = await context.Database.SqlQueryRaw<string>("SELECT Value AS Value FROM ParallelSyncB WHERE Id = 'b2'").FirstAsync(TestContext.Current.CancellationToken);
			Assert.Equal("w2", lastB);
		}

		[Fact]
		public async Task SyncTablesInParallel_ShouldOverlapFetchWithGatedInsert_AndSerializeInserts()
		{
			// Arrange — table A's insert is gated by the test; table B's fetch must still proceed while
			// the gate is held, and inserts must never interleave (write lock).
			await using var context = new DatabaseContext(_contextOptions);
			using var client = CreateClient(context);

			var insertGate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
			var tableAInsertStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
			var tableBFetchStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
			var insertedChunkIds = new ConcurrentBag<string>();
			var insertInProgress = 0;

			// Overlap signal, written from multiple table tasks. An int flag mutated via Interlocked
			// (matching insertInProgress) avoids the cross-thread visibility race a plain bool would have.
			var overlapFlag = 0;

			var sourceA = new CountingChunkSource([Row("a1", "v1"), Row("a2", "v2")]);
			var sourceB = new CountingChunkSource([Row("b1", "w1")], () => tableBFetchStarted.TrySetResult(true));

			var syncTask = client.SyncTablesInParallelAsync(
				new List<(string TableName, long ExpectedRows)> { ("TableA", 2), ("TableB", 1) },
				(name, _) => name == "TableA" ? sourceA : sourceB,
				async (tableName, chunk, ct) =>
				{
					// Detect whether two inserts ever interleave (the write lock must prevent that).
					if (Interlocked.CompareExchange(ref insertInProgress, 1, 0) != 0)
					{
						Interlocked.Exchange(ref overlapFlag, 1);
					}

					try
					{
						if (tableName == "TableA")
						{
							tableAInsertStarted.TrySetResult(true);
							await insertGate.Task; // hold the write lock while gated
						}

						insertedChunkIds.Add((string)chunk[0]["Id"]);
					}
					finally
					{
						Interlocked.Exchange(ref insertInProgress, 0);
					}
				},
				progress: null,
				totalRecordsToSync: 3,
				cancellationToken: TestContext.Current.CancellationToken);

			// Table A's insert must start and hold the write lock while gated...
			await tableAInsertStarted.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

			// ...while table B's FETCH still proceeds (fetches never take the write lock)...
			await tableBFetchStarted.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

			// Release the gate; the whole sync must complete.
			insertGate.SetResult(true);
			await syncTask.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

			// Assert — the gated insert overlapped with table B's fetch, inserts never interleaved, and
			// every chunk was inserted exactly once.
			Assert.Equal(0, Volatile.Read(ref overlapFlag));
			Assert.Equal(["a1", "a2", "b1"], insertedChunkIds.OrderBy(id => id).ToArray());
			Assert.True(sourceB.MoveNextCallCount >= 1);
		}

		[Fact]
		public async Task SyncTablesInParallel_ShouldSurfaceFirstRealException_NotSiblingCancellation()
		{
			// Arrange — table A's insert faults AFTER suspending, so table B is genuinely in flight
			// (a fully synchronous fault would abort B at the concurrency gate before its fetch starts,
			// which is equally correct fail-fast behavior but not what this test pins). Table B's fetch
			// blocks like an in-flight gRPC page until the shared linked CTS cancels it.
			await using var context = new DatabaseContext(_contextOptions);
			using var client = CreateClient(context);

			var siblingFetchCancelled = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

			var syncTask = client.SyncTablesInParallelAsync(
				new List<(string TableName, long ExpectedRows)> { ("TableA", 1), ("TableB", 99) },
				(name, ct) => name == "TableA"
					? Chunks(Row("a1", "v1"))
					: BlockingFetch(siblingFetchCancelled, ct),
				async (tableName, chunk, ct) =>
				{
					if (tableName == "TableA")
					{
						await Task.Delay(50, ct);
						throw new InvalidOperationException("boom");
					}
				},
				progress: null,
				totalRecordsToSync: 100,
				cancellationToken: TestContext.Current.CancellationToken);

			// Act & Assert — the real error surfaces, not the sibling's OperationCanceledException.
			var ex = await Assert.ThrowsAsync<InvalidOperationException>(
				() => syncTask.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));

			Assert.Equal("boom", ex.Message);
			Assert.True(
				siblingFetchCancelled.Task.IsCompleted,
				"the sibling's in-flight fetch must observe the cancellation before the sync completes");
		}

		[Fact]
		public async Task SyncTablesInParallel_ShouldKeepBoundedConcurrency()
		{
			// Arrange — more tables than the concurrency bound; each fetch blocks until released so the
			// in-flight set is directly observable.
			await using var context = new DatabaseContext(_contextOptions);
			using var client = CreateClient(context);

			var tableCount = PortfolioClient.MaxParallelTableSyncs + 2;
			var fetchGate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
			var thirdFetchStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
			var startedTables = new ConcurrentBag<string>();
			var insertedTables = new ConcurrentBag<string>();

			var tables = Enumerable.Range(0, tableCount)
				.Select(i => (TableName: $"Table{i}", ExpectedRows: 1L))
				.ToList();

			var syncTask = client.SyncTablesInParallelAsync(
				tables,
				(name, _) => GatedFetch(name, fetchGate, startedTables, thirdFetchStarted),
				(tableName, chunk, ct) =>
				{
					insertedTables.Add(tableName);
					return Task.CompletedTask;
				},
				progress: null,
				totalRecordsToSync: tableCount,
				cancellationToken: TestContext.Current.CancellationToken);

			try
			{
				// The concurrency gate must allow exactly MaxParallelTableSyncs tables in flight: the
				// remaining tables cannot start while the in-flight ones are blocked in their fetch.
				await thirdFetchStarted.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
				Assert.Equal(PortfolioClient.MaxParallelTableSyncs, startedTables.Count);
				Assert.DoesNotContain($"Table{PortfolioClient.MaxParallelTableSyncs}", startedTables);

				fetchGate.SetResult(true);
				await syncTask.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
			}
			finally
			{
				fetchGate.TrySetResult(true);
			}

			// Assert — once released, every table completes exactly once.
			Assert.Equal(tableCount, insertedTables.Count);
			foreach (var table in tables)
			{
				Assert.Contains(table.TableName, insertedTables);
			}
		}

		private async IAsyncEnumerable<List<Dictionary<string, object>>> GatedFetch(
			string tableName,
			TaskCompletionSource<bool> fetchGate,
			ConcurrentBag<string> startedTables,
			TaskCompletionSource<bool> thirdFetchStarted)
		{
			var startCount = Interlocked.Increment(ref _fetchStartCount);
			startedTables.Add(tableName);
			if (startCount == PortfolioClient.MaxParallelTableSyncs)
			{
				thirdFetchStarted.TrySetResult(true);
			}

			await fetchGate.Task;
			yield return Row($"{tableName}-1", "v1");
		}

		private static async IAsyncEnumerable<List<Dictionary<string, object>>> BlockingFetch(
			TaskCompletionSource<bool> siblingFetchCancelled,
			[EnumeratorCancellation] CancellationToken cancellationToken)
		{
			// Block like an in-flight gRPC page until the sync cancels it.
			try
			{
				await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
			}
			catch (OperationCanceledException)
			{
				siblingFetchCancelled.SetResult(true);
				throw;
			}

			yield break;
		}

		private sealed class CountingChunkSource : IAsyncEnumerable<List<Dictionary<string, object>>>
		{
			private readonly List<List<Dictionary<string, object>>> _chunks;
			private readonly Action? _onFirstMoveNext;

			public CountingChunkSource(List<List<Dictionary<string, object>>> chunks, Action? onFirstMoveNext = null)
			{
				_chunks = chunks;
				_onFirstMoveNext = onFirstMoveNext;
			}

			public int MoveNextCallCount;

			public IAsyncEnumerator<List<Dictionary<string, object>>> GetAsyncEnumerator(CancellationToken cancellationToken = default)
			{
				return new Enumerator(this);
			}

			private sealed class Enumerator(CountingChunkSource source) : IAsyncEnumerator<List<Dictionary<string, object>>>
			{
				private int _index;

				public List<Dictionary<string, object>> Current => source._chunks[_index - 1];

				public ValueTask<bool> MoveNextAsync()
				{
					source.MoveNextCallCount++;
					if (source.MoveNextCallCount == 1)
					{
						source._onFirstMoveNext?.Invoke();
					}

					var index = _index;
					_index++;

					if (index >= source._chunks.Count)
					{
						return ValueTask.FromResult(false);
					}

					return ValueTask.FromResult(true);
				}

				public ValueTask DisposeAsync() => ValueTask.CompletedTask;
			}
		}

		public void Dispose()
		{
			_connection.Dispose();
			GC.SuppressFinalize(this);
		}
	}
}