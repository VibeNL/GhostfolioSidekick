using DotLLM.Server;

namespace GhostfolioSidekick.PortfolioViewer.ApiService.AiServer
{
	/// <summary>
	/// Model management helpers for the dotLLM server state: swapping loaded models.
	/// </summary>
	public static class AiServerModels
	{
		/// <summary>The file name of the model currently loaded into <paramref name="state"/>, or null when nothing is ready.</summary>
		public static string? LoadedGgufFile(ServerState state) =>
			state.IsReady && !string.IsNullOrEmpty(state.LoadedModelPath) ? Path.GetFileName(state.LoadedModelPath) : null;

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

				state.Options = options; // /v1/models and completions advertise the model from this record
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
				state.CurrentGguf = newState.CurrentGguf; // owns the memory-mapped file; must stay reachable so swaps can release it
				state.DraftModel = newState.DraftModel;
				state.DraftModelPath = newState.DraftModelPath;
				state.DraftGguf = newState.DraftGguf;
			}, cancellationToken);
		}
	}
}
