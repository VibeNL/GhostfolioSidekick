using GhostfolioSidekick.PortfolioViewer.WASM.Clients;

namespace GhostfolioSidekick.PortfolioViewer.WASM.UnitTests.Clients
{
	/// <summary>
	/// Tests for the single-slot fetch/insert prefetch pipeline used during sync.
	/// </summary>
	public class PortfolioClientPipelineTests
	{
		private static List<Dictionary<string, object>> Chunk(string id) =>
			[new() { ["Id"] = id }];

		[Fact]
		public async Task SyncChunks_ProcessesAllChunksInOrder()
		{
			var source = new ControllableChunkSource([Chunk("a"), Chunk("b"), Chunk("c")]);
			var processed = new List<string>();

			await PortfolioClient.SyncChunksWithPrefetchAsync(
				source,
				(chunk, _) =>
				{
					processed.Add((string)chunk[0]["Id"]);
					return Task.CompletedTask;
				},
				TestContext.Current.CancellationToken);

			Assert.Equal(["a", "b", "c"], processed);
			Assert.Equal(1, source.DisposeCount);
		}

		[Fact]
		public async Task SyncChunks_PrefetchesNextChunkBeforeProcessingCurrent()
		{
			var source = new ControllableChunkSource([Chunk("a"), Chunk("b"), Chunk("c")]);
			var moveNextCallsAtProcessTime = new List<int>();

			await PortfolioClient.SyncChunksWithPrefetchAsync(
				source,
				(_, _) =>
				{
					// While chunk i is processed, the fetch for chunk i+1 must already have started.
					moveNextCallsAtProcessTime.Add(source.MoveNextCallCount);
					return Task.CompletedTask;
				},
				TestContext.Current.CancellationToken);

			// First MoveNext primes the pipeline; each processing step must see the next prefetch already issued.
			Assert.Equal([2, 3, 4], moveNextCallsAtProcessTime);
		}

		[Fact]
		public async Task SyncChunks_ProcessFailure_PropagatesAndDisposesWithoutAwaitingPendingFetch()
		{
			var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
			var source = new ControllableChunkSource([Chunk("a"), Chunk("b"), Chunk("c")])
			{
				GatedMoveNext = gate.Task
			};
			var callCount = 0;

			// Chunk "b" processing fails while the fetch for chunk "c" is still pending.
			var pipelineTask = PortfolioClient.SyncChunksWithPrefetchAsync(
				source,
				(chunk, _) =>
				{
					callCount++;
					if ((string)chunk[0]["Id"] == "b")
					{
						throw new InvalidOperationException("boom");
					}

					return Task.CompletedTask;
				},
				TestContext.Current.CancellationToken);

			// The failure must propagate without waiting for the gated (pending) fetch to complete.
			await Assert.ThrowsAsync<InvalidOperationException>(() => pipelineTask.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
			Assert.Equal(2, callCount);
			Assert.Equal(1, source.DisposeCount);

			// Faulting the pending fetch afterwards must not hang and must stay observed.
			gate.SetException(new OperationCanceledException());
			await Task.Delay(50, TestContext.Current.CancellationToken);
		}

		[Fact]
		public async Task SyncChunks_PassesCancellationTokenToEnumerator()
		{
			using var cts = new CancellationTokenSource();
			var source = new ControllableChunkSource([Chunk("a")]);

			await PortfolioClient.SyncChunksWithPrefetchAsync(
				source,
				(_, _) => Task.CompletedTask,
				cts.Token);

			Assert.Equal(cts.Token, source.EnumeratorToken);
		}

		private sealed class ControllableChunkSource : IAsyncEnumerable<List<Dictionary<string, object>>>
		{
			private readonly List<List<Dictionary<string, object>>> _chunks;

			public ControllableChunkSource(List<List<Dictionary<string, object>>> chunks) => _chunks = chunks;

			public int MoveNextCallCount;
			public int DisposeCount;
			public CancellationToken EnumeratorToken;

			/// <summary>When set, the MoveNextAsync that would deliver the last chunk returns this pending task instead.</summary>
			public Task<bool>? GatedMoveNext;

			public IAsyncEnumerator<List<Dictionary<string, object>>> GetAsyncEnumerator(CancellationToken cancellationToken = default)
			{
				EnumeratorToken = cancellationToken;
				return new Enumerator(this);
			}

			private sealed class Enumerator(ControllableChunkSource source) : IAsyncEnumerator<List<Dictionary<string, object>>>
			{
				private int _index;

				public List<Dictionary<string, object>> Current => source._chunks[_index - 1];

				public ValueTask<bool> MoveNextAsync()
				{
					source.MoveNextCallCount++;
					var index = _index;
					_index++;

					if (source.GatedMoveNext is not null && index == source._chunks.Count - 1)
					{
						// Keep the pipeline's pending fetch stuck on the gate.
						return new ValueTask<bool>(source.GatedMoveNext);
					}

					if (index >= source._chunks.Count)
					{
						return ValueTask.FromResult(false);
					}

					return ValueTask.FromResult(true);
				}

				public ValueTask DisposeAsync()
				{
					source.DisposeCount++;
					return ValueTask.CompletedTask;
				}
			}
		}
	}
}