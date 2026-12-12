using Microsoft.Extensions.AI;

namespace GhostfolioSidekick.AI.Common
{
	public interface ICustomChatClient : IChatClient
	{
		ICustomChatClient Clone();

		ChatMode ChatMode { get; set; }

		Task InitializeAsync(IProgress<InitializeProgress> OnProgress, CancellationToken cancellationToken = default);

		/// <summary>Returns the id of the model currently loaded by the client, or null when unknown.</summary>
		Task<string?> GetLoadedModelAsync() => Task.FromResult<string?>(null);
	}

	public enum ChatMode
	{
		Chat,
		ChatWithThinking,
		FunctionCalling
	}
}
