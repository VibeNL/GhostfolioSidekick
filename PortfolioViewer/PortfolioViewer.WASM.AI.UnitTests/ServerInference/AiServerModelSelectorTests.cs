using AwesomeAssertions;
using GhostfolioSidekick.PortfolioViewer.WASM.AI.ServerInference;
using Microsoft.JSInterop;

namespace GhostfolioSidekick.PortfolioViewer.WASM.AI.UnitTests.ServerInference
{
	/// <summary>
	/// Tests for <see cref="AiServerModelSelector"/>: localStorage persistence of the (dynamic) server-model selection.
	/// </summary>
	public class AiServerModelSelectorTests
	{
		[Fact]
		public async Task LoadSelectionAsync_NoStoredValue_ReturnsAuto()
		{
			var selector = new AiServerModelSelector(new FakeJsRuntime());

			var id = await selector.LoadSelectionAsync();

			id.Should().Be("");
		}

		[Fact]
		public async Task LoadSelectionAsync_WithStoredId_ReturnsIt()
		{
			var js = new FakeJsRuntime { StoredValue = "qwen3:8b" };
			var selector = new AiServerModelSelector(js);

			var id = await selector.LoadSelectionAsync();

			id.Should().Be("qwen3:8b");
		}

		[Fact]
		public async Task SelectAsync_PersistsAndReturnsSelection()
		{
			var js = new FakeJsRuntime();
			var selector = new AiServerModelSelector(js);

			await selector.SelectAsync("qwen2.5:3b");

			selector.SelectedId.Should().Be("qwen2.5:3b");
			var call = js.Calls.Single(c => c.Identifier == "localStorage.setItem");
			call.Args.Should().Equal("ghostfolioSidekick.aiServerModel", "qwen2.5:3b");
		}

		[Fact]
		public async Task SelectAsync_BlankId_SelectsAuto()
		{
			var js = new FakeJsRuntime { StoredValue = "qwen3:8b" };
			var selector = new AiServerModelSelector(js);
			await selector.LoadSelectionAsync();

			await selector.SelectAsync("  ");

			selector.SelectedId.Should().Be("");
		}

		[Fact]
		public async Task SelectAsync_WhileInitialLoadPending_SelectionWins()
		{
			// The initial localStorage read is still in flight when the user picks: once the load completes it must not clobber the fresh pick.
			var js = new FakeJsRuntime { StoredValue = "stored-model" };
			js.GateInitialGetItem();
			var selector = new AiServerModelSelector(js);

			var loadTask = selector.LoadSelectionAsync();
			var selectTask = selector.SelectAsync("picked-model");

			js.CompleteGetItem();

			await loadTask;
			await selectTask;

			selector.SelectedId.Should().Be("picked-model", "a selection issued while the load was pending must win");
			js.Calls.Should().Contain(c => c.Identifier == "localStorage.setItem" && (string?)c.Args[1] == "picked-model");
		}

		private sealed class FakeJsRuntime : IJSRuntime
		{
			public string? StoredValue;

			public List<(string Identifier, object?[] Args)> Calls { get; } = [];

			/// <summary>When set, the next localStorage.getItem stays pending until <see cref="CompleteGetItem"/> is called.</summary>
			private TaskCompletionSource<string?>? GetItemGate;

			public void GateInitialGetItem() => GetItemGate = new(TaskCreationOptions.RunContinuationsAsynchronously);

			public void CompleteGetItem() => GetItemGate?.TrySetResult(StoredValue);

			public ValueTask<T> InvokeAsync<T>(string identifier, object?[]? args)
			{
				Calls.Add((identifier, args ?? []));

				if (identifier == "localStorage.getItem")
				{
					return new ValueTask<T>(GetStoredValueAsync<T>());
				}

				return new ValueTask<T>(default(T)!);
			}

			private async Task<T> GetStoredValueAsync<T>()
			{
				var value = GetItemGate is null ? StoredValue : await GetItemGate.Task;
				return (T)(object?)value!;
			}

			public ValueTask<T> InvokeAsync<T>(string identifier, CancellationToken cancellationToken, object?[]? args) => InvokeAsync<T>(identifier, args);

			public ValueTask<IJSObjectReference> InvokeConstructorAsync(string identifier, object?[]? args) => throw new NotSupportedException();

			public ValueTask<IJSObjectReference> InvokeConstructorAsync(string identifier, CancellationToken cancellationToken, object?[]? args) => throw new NotSupportedException();

			public ValueTask<T> GetValueAsync<T>(string name) => throw new NotSupportedException();

			public ValueTask<T> GetValueAsync<T>(string name, CancellationToken cancellationToken) => throw new NotSupportedException();

			public ValueTask SetValueAsync<T>(string name, T value) => throw new NotSupportedException();

			public ValueTask SetValueAsync<T>(string name, T value, CancellationToken cancellationToken) => throw new NotSupportedException();
		}
	}
}