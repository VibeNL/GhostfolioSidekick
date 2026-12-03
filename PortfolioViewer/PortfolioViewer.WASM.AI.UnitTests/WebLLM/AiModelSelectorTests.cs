using AwesomeAssertions;
using GhostfolioSidekick.AI.Common;
using GhostfolioSidekick.PortfolioViewer.WASM.AI.WebLLM;
using Microsoft.JSInterop;

namespace GhostfolioSidekick.PortfolioViewer.WASM.AI.UnitTests.WebLLM
{
	/// <summary>
	/// Tests for <see cref="AiModelSelector"/>: localStorage persistence and the preference ladder.
	/// </summary>
	public class AiModelSelectorTests
	{
		private const string MobileUserAgent = "Mozilla/5.0 (Linux; Android 14; Pixel 8) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0 Mobile Safari/537.36";
		private const string DesktopUserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0 Safari/537.36";

		[Fact]
		public async Task LoadSelectionAsync_NoStoredValue_ReturnsAuto()
		{
			var selector = new AiModelSelector(new FakeJsRuntime());

			var id = await selector.LoadSelectionAsync();

			id.Should().Be(AiModelCatalog.Auto);
		}

		[Fact]
		public async Task LoadSelectionAsync_WithStoredId_ReturnsIt()
		{
			var js = new FakeJsRuntime { StoredValue = "Qwen3-1.7B-q4f32_1-MLC" };
			var selector = new AiModelSelector(js);

			var id = await selector.LoadSelectionAsync();

			id.Should().Be("Qwen3-1.7B-q4f32_1-MLC");
		}

		[Fact]
		public async Task LoadSelectionAsync_WithUnknownStoredValue_FallsBackToAuto()
		{
			var js = new FakeJsRuntime { StoredValue = "some-old-model" };
			var selector = new AiModelSelector(js);

			var id = await selector.LoadSelectionAsync();

			id.Should().Be(AiModelCatalog.Auto);
		}

		[Fact]
		public async Task SelectAsync_ShouldPersistSelection()
		{
			var js = new FakeJsRuntime();
			var selector = new AiModelSelector(js);

			await selector.SelectAsync("Qwen3-1.7B-q4f32_1-MLC");

			selector.SelectedId.Should().Be("Qwen3-1.7B-q4f32_1-MLC");
			var call = js.Calls.Single(c => c.Identifier == "localStorage.setItem");
			call.Args.Should().Equal("ghostfolioSidekick.aiModel", "Qwen3-1.7B-q4f32_1-MLC");
		}

		[Fact]
		public async Task SelectAsync_Auto_ShouldPersistAuto()
		{
			var js = new FakeJsRuntime();
			var selector = new AiModelSelector(js);

			await selector.SelectAsync(AiModelCatalog.Auto);

			selector.SelectedId.Should().Be(AiModelCatalog.Auto);
			js.Calls.Should().Contain(c => c.Identifier == "localStorage.setItem");
		}

		[Fact]
		public async Task SelectAsync_UnknownId_ShouldThrow()
		{
			var selector = new AiModelSelector(new FakeJsRuntime());

			await Assert.ThrowsAsync<ArgumentException>(() => selector.SelectAsync("not-a-model"));
		}

		[Fact]
		public async Task GetPreferenceLadder_AutoOnDesktop_ReturnsFullList()
		{
			var js = new FakeJsRuntime { UserAgent = DesktopUserAgent };
			var selector = new AiModelSelector(js);

			var ladder = await selector.GetPreferenceLadderAsync();

			ladder.Should().Equal(
				"Qwen3-4B-q4f32_1-MLC",
				"Qwen3-1.7B-q4f32_1-MLC",
				"Qwen3-0.6B-q4f32_1-MLC");
		}

		[Fact]
		public async Task GetPreferenceLadder_AutoOnMobile_SkipsLargestModel()
		{
			var js = new FakeJsRuntime { UserAgent = MobileUserAgent };
			var selector = new AiModelSelector(js);

			var ladder = await selector.GetPreferenceLadderAsync();

			ladder.Should().Equal(
				"Qwen3-1.7B-q4f32_1-MLC",
				"Qwen3-0.6B-q4f32_1-MLC");
		}

		[Fact]
		public async Task GetPreferenceLadder_ExplicitSelectionOnMobile_KeepsSelectedModelFirst()
		{
			var js = new FakeJsRuntime { StoredValue = "Qwen3-4B-q4f32_1-MLC", UserAgent = MobileUserAgent };
			var selector = new AiModelSelector(js);

			var ladder = await selector.GetPreferenceLadderAsync();

			ladder.Should().Equal(
				"Qwen3-4B-q4f32_1-MLC",
				"Qwen3-1.7B-q4f32_1-MLC",
				"Qwen3-0.6B-q4f32_1-MLC");
		}

		private sealed class FakeJsRuntime : IJSRuntime
		{
			public string? StoredValue;
			public string UserAgent = DesktopUserAgent;
			public List<(string Identifier, object?[] Args)> Calls { get; } = [];

			public ValueTask<T> InvokeAsync<T>(string identifier, object?[]? args)
			{
				Calls.Add((identifier, args ?? []));

				if (identifier == "localStorage.getItem")
				{
					object? value = StoredValue;
					return new ValueTask<T>((T)value!);
				}

				if (identifier == "navigator.userAgent")
				{
					return new ValueTask<T>((T)(object)UserAgent);
				}

				T none = default!;
				return new ValueTask<T>(none);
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
