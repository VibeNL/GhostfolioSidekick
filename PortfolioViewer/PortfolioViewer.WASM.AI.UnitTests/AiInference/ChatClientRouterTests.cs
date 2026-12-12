using System.Runtime.CompilerServices;
using AwesomeAssertions;
using GhostfolioSidekick.AI.Common;
using GhostfolioSidekick.PortfolioViewer.WASM.AI.AiInference;
using Microsoft.Extensions.AI;

namespace GhostfolioSidekick.PortfolioViewer.WASM.AI.UnitTests.AiInference
{
	/// <summary>
	/// Tests for <see cref="ChatClientRouter"/>: per-call routing to the backend selected by the user.
	/// </summary>
	public class ChatClientRouterTests
	{
		private readonly TestModeSelector _selector = new();
		private readonly FakeBackend _local = new("local");
		private readonly FakeBackend _server = new("server");

		[Fact]
		public async Task Streaming_LocalMode_RoutesToLocalOnly()
		{
			var router = CreateRouter();
			_selector.Select(AiInferenceMode.Local);

			var updates = await CollectAsync(router, [new ChatMessage(ChatRole.User, "hi")]);

			updates.Select(u => u.Text).Should().Equal("local");
			_local.LastMessages.Should().NotBeNull();
			_server.LastMessages.Should().BeNull();
		}

		[Fact]
		public async Task Streaming_ServerMode_RoutesToServerOnly()
		{
			var router = CreateRouter();
			_selector.Select(AiInferenceMode.Server);

			var updates = await CollectAsync(router, [new ChatMessage(ChatRole.User, "hi")]);

			updates.Select(u => u.Text).Should().Equal("server");
			_local.LastMessages.Should().BeNull();
			_server.LastMessages.Should().NotBeNull();
		}

		[Fact]
		public async Task Streaming_ModeSwitchedAtRuntime_ChangesRouting()
		{
			var router = CreateRouter();
			_selector.Select(AiInferenceMode.Local);
			await CollectAsync(router, [new ChatMessage(ChatRole.User, "hi")]);
			_selector.Select(AiInferenceMode.Server);

			var updates = await CollectAsync(router, [new ChatMessage(ChatRole.User, "again")]);

			updates.Select(u => u.Text).Should().Equal("server");
		}

		[Fact]
		public async Task Streaming_ForwardsChatModeToActiveBackend()
		{
			var router = CreateRouter();
			router.ChatMode = ChatMode.FunctionCalling;
			_selector.Select(AiInferenceMode.Local);

			await CollectAsync(router, [new ChatMessage(ChatRole.User, "hi")]);

			_local.ChatMode.Should().Be(ChatMode.FunctionCalling);
			_server.ChatMode.Should().Be(ChatMode.Chat);
		}

		[Fact]
		public async Task InitializeAsync_DelegatesOnlyToActiveBackend()
		{
			var router = CreateRouter();
			_selector.Select(AiInferenceMode.Server);

			await router.InitializeAsync(new ProgressRecorder(), TestContext.Current.CancellationToken);

			_server.Initialized.Should().BeTrue();
			_server.LastInitializeCancellationToken.Should().Be(TestContext.Current.CancellationToken);
			_local.Initialized.Should().BeFalse();
		}

		[Fact]
		public async Task GetLoadedModelAsync_DelegatesToActiveBackend()
		{
			var router = CreateRouter();
			_selector.Select(AiInferenceMode.Server);

			var model = await router.GetLoadedModelAsync();

			model.Should().Be("server");
		}

		[Fact]
		public async Task Clone_SharesBackendsAndCopiesChatMode()
		{
			var router = CreateRouter();
			router.ChatMode = ChatMode.FunctionCalling;
			var clone = (ICustomChatClient)router.Clone();

			clone.ChatMode.Should().Be(ChatMode.FunctionCalling);

			_selector.Select(AiInferenceMode.Server);
			await CollectAsync(clone, [new ChatMessage(ChatRole.User, "hi")]);

			_server.LastMessages.Should().NotBeNull();
		}

		private ChatClientRouter CreateRouter() => new(_selector, _local, _server);

		private static async Task<List<ChatResponseUpdate>> CollectAsync(ICustomChatClient client, List<ChatMessage> messages)
		{
			var updates = new List<ChatResponseUpdate>();
			await foreach (var update in client.GetStreamingResponseAsync(messages))
			{
				updates.Add(update);
			}

			return updates;
		}

		private sealed class ProgressRecorder : IProgress<InitializeProgress>
		{
			public void Report(InitializeProgress value)
			{
			}
		}

		private sealed class TestModeSelector : IAiInferenceModeSelector
		{
			public AiInferenceMode Selected { get; private set; } = AiInferenceMode.Local;

			public void Select(AiInferenceMode mode) => Selected = mode;

			public Task<AiInferenceMode> LoadSelectionAsync() => Task.FromResult(Selected);

			public Task SelectAsync(AiInferenceMode mode)
			{
				Select(mode);
				return Task.CompletedTask;
			}
		}

		private sealed class FakeBackend(string name) : ICustomChatClient
		{
			public ChatMode ChatMode { get; set; } = ChatMode.Chat;
			public List<ChatMessage>? LastMessages { get; private set; }
			public bool Initialized;
			public CancellationToken? LastInitializeCancellationToken;

			public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
			{
				LastMessages = messages.ToList();
				return Task.FromResult(new ChatResponse([new ChatMessage(ChatRole.Assistant, name)]));
			}

			public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
			{
				LastMessages = messages.ToList();
				yield return new ChatResponseUpdate(ChatRole.Assistant, name);
			}

			public object? GetService(Type serviceType, object? serviceKey = null) => this;

			public Task InitializeAsync(IProgress<InitializeProgress> OnProgress, CancellationToken cancellationToken = default)
			{
				Initialized = true;
				LastInitializeCancellationToken = cancellationToken;
				return Task.CompletedTask;
			}

			public Task<string?> GetLoadedModelAsync() => Task.FromResult<string?>(name);

			public ICustomChatClient Clone() => new FakeBackend(name);

			public void Dispose()
			{
				GC.SuppressFinalize(this);
			}
		}
	}
}
