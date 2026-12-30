using System.Runtime.CompilerServices;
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
		public async Task SyncChunks_ProcessFailure_RealIterator_OriginalErrorPropagates_NotDisposeFailure()
		{
			// Regression: disposing a real async iterator while a MoveNextAsync is pending throws
			// NotSupportedException, masking the original insertion error. The pipeline must cancel the
			// fetch and await the pending move BEFORE disposing.
			var cancellationObserved = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
			var chunks = new List<List<Dictionary<string, object>>>{ Chunk("a"), Chunk("b") };

			var pipelineTask = PortfolioClient.SyncChunksWithPrefetchAsync(
				BlockingChunkIterator(chunks, cancellationObserved, TestContext.Current.CancellationToken),
				(chunk, _) =>
				{
					if ((string)chunk[0]["Id"] == "b")
					{
						throw new InvalidOperationException("boom");
					}

					return Task.CompletedTask;
				},
				TestContext.Current.CancellationToken);

			var ex = await Assert.ThrowsAsync<InvalidOperationException>(
				() => pipelineTask.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
			Assert.Equal("boom", ex.Message);
			Assert.True(
				cancellationObserved.Task.IsCompleted,
				"the pending fetch must observe the cancellation before the iterator is disposed");
		}

		private static async IAsyncEnumerable<List<Dictionary<string, object>>> BlockingChunkIterator(
			List<List<Dictionary<string, object>>> chunks,
			TaskCompletionSource<bool> cancellationObserved,
			[EnumeratorCancellation] CancellationToken cancellationToken)
		{
			foreach (var chunk in chunks)
			{
				yield return chunk;
			}

			// The final MoveNext blocks like an in-flight gRPC page until it is cancelled.
			try
			{
				await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
			}
			catch (OperationCanceledException)
			{
				cancellationObserved.SetResult(true);
				throw;
			}
		}

		private sealed class ControllableChunkSource : IAsyncEnumerable<List<Dictionary<string, object>>>
		{
			private readonly List<List<Dictionary<string, object>>> _chunks;

			public ControllableChunkSource(List<List<Dictionary<string, object>>> chunks) => _chunks = chunks;

			public int MoveNextCallCount;
			public int DisposeCount;

			public IAsyncEnumerator<List<Dictionary<string, object>>> GetAsyncEnumerator(CancellationToken cancellationToken = default)
			{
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