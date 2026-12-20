using System.Runtime.CompilerServices;
using GhostfolioSidekick.AI.Common;
using Microsoft.Extensions.AI;

namespace GhostfolioSidekick.PortfolioViewer.WASM.AI.AiInference
{
	/// <summary>
	/// Routes chat requests to the inference backend selected by the user (WebLLM in the browser, or an external OpenAI-compatible server).
	/// The selection is resolved per call so it can be switched at runtime; clones share the same backends and selector.
	/// </summary>
	public sealed class ChatClientRouter(IAiInferenceModeSelector modeSelector, ICustomChatClient local, ICustomChatClient server) : ICustomChatClient
	{
		private ICustomChatClient Active => modeSelector.Selected == AiInferenceMode.Server ? server : local;

		public ChatMode ChatMode { get; set; } = ChatMode.Chat;

		public async Task<ChatResponse> GetResponseAsync(
			IEnumerable<ChatMessage> messages,
			ChatOptions? options = null,
			CancellationToken cancellationToken = default)
		{
			var active = Active;
			active.ChatMode = this.ChatMode;
			return await active.GetResponseAsync(messages, options, cancellationToken);
		}

		public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
			IEnumerable<ChatMessage> messages,
			ChatOptions? options = null,
			[EnumeratorCancellation] CancellationToken cancellationToken = default)
		{
			var active = Active;
			active.ChatMode = this.ChatMode;
			await foreach (var update in active.GetStreamingResponseAsync(messages, options, cancellationToken))
			{
				yield return update;
			}
		}

		public object? GetService(Type serviceType, object? serviceKey = null) => this;

		public Task InitializeAsync(IProgress<InitializeProgress> OnProgress, CancellationToken cancellationToken = default) => Active.InitializeAsync(OnProgress, cancellationToken);

		public Task<string?> GetLoadedModelAsync() => Active.GetLoadedModelAsync();

		public ICustomChatClient Clone() => new ChatClientRouter(modeSelector, local, server) { ChatMode = ChatMode };

		public void Dispose()
		{
			GC.SuppressFinalize(this);
		}
	}
}
