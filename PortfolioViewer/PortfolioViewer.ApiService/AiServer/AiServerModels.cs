using DotLLM.Server;

namespace GhostfolioSidekick.PortfolioViewer.ApiService.AiServer
{
	/// <summary>
	/// Model management helpers for the dotLLM server state: swapping loaded models.
	/// </summary>
	public static class AiServerModels
	{
		/// <summary>The file name of the model currently loaded into <paramref name="state"/>, or null when nothing is loaded.</summary>
		public static string? LoadedGgufFile(ServerState state) =>
			string.IsNullOrEmpty(state.LoadedModelPath) ? null : Path.GetFileName(state.LoadedModelPath);

		/// <summary>
		/// Swaps the loaded model on a running server state: disposes the current model (if any), loads <paramref name="modelPath"/>,
		/// and copies all shared configuration from the freshly loaded state. Inference returns 503 while the swap is in flight.
		/// </summary>
		public static async Task SwapModelAsync(ServerState state, string modelPath, CancellationToken cancellationToken = default)
		{
			var options = state.Options with { Model = modelPath, ModelId = Path.GetFileNameWithoutExtension(modelPath) };

			await state.SwapModelAsync(async () =>
			{
				var newState = await Task.Run(() => ServerStartup.LoadModel(modelPath, options), cancellationToken);

				state.Config = newState.Config;
				state.Model = newState.Model;
				state.Tokenizer = newState.Tokenizer;
				state.ChatTemplate = newState.ChatTemplate;
				state.Generator = newState.Generator;
				state.ToolCallParser = newState.ToolCallParser;
				state.KvCacheConfig = newState.KvCacheConfig;
				state.KvCacheFactory = newState.KvCacheFactory;
				state.PagedFactory = newState.PagedFactory;
				state.PrefixCache = newState.PrefixCache;
				state.LoadedModelPath = modelPath;
			}, cancellationToken);
		}
	}
}
