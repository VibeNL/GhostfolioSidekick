using AwesomeAssertions;
using GhostfolioSidekick.PortfolioViewer.WASM.AI.AiInference;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;
using Moq;

namespace GhostfolioSidekick.PortfolioViewer.WASM.AI.UnitTests.AiInference
{
	/// <summary>
	/// Tests for <see cref="AiInferenceModeSelector"/>: localStorage persistence of the inference mode.
	/// </summary>
	public class AiInferenceModeSelectorTests
	{
		private readonly Mock<ILogger<AiInferenceModeSelector>> _logger = new();

		[Fact]
		public async Task LoadSelectionAsync_NoStoredValue_ReturnsServer()
		{
			var selector = new AiInferenceModeSelector(new FakeJsRuntime(), _logger.Object);

			var mode = await selector.LoadSelectionAsync();

			mode.Should().Be(AiInferenceMode.Server);
		}

		[Fact]
		public async Task LoadSelectionAsync_WithStoredServer_ReturnsServer()
		{
			var js = new FakeJsRuntime { StoredValue = "Server" };

			var mode = await new AiInferenceModeSelector(js, _logger.Object).LoadSelectionAsync();

			mode.Should().Be(AiInferenceMode.Server);
		}

		[Fact]
		public async Task LoadSelectionAsync_WithUnknownStoredValue_FallsBackToServer()
		{
			var js = new FakeJsRuntime { StoredValue = "garbage" };

			var mode = await new AiInferenceModeSelector(js, _logger.Object).LoadSelectionAsync();

			mode.Should().Be(AiInferenceMode.Server);
		}

		[Fact]
		public async Task SelectAsync_ShouldPersistSelection()
		{
			var js = new FakeJsRuntime();
			var selector = new AiInferenceModeSelector(js, _logger.Object);

			await selector.SelectAsync(AiInferenceMode.Server);

			selector.Selected.Should().Be(AiInferenceMode.Server);
			var call = js.Calls.Single(c => c.Identifier == "localStorage.setItem");
			call.Args.Should().Equal("ghostfolioSidekick.aiInferenceMode", "Server");
		}

		private sealed class FakeJsRuntime : IJSRuntime
		{
			public string? StoredValue;
			public List<(string Identifier, object?[] Args)> Calls { get; } = [];

			public ValueTask<T> InvokeAsync<T>(string identifier, object?[]? args)
			{
				Calls.Add((identifier, args ?? []));

				if (identifier == "localStorage.getItem")
				{
					object? value = StoredValue;
					return new ValueTask<T>((T)value!);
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
