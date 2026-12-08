using DotLLM.HuggingFace;
using DotLLM.Server;

namespace GhostfolioSidekick.PortfolioViewer.ApiService.AiServer
{
	/// <summary>
	/// Model management helpers for the dotLLM server state: downloading GGUF files from HuggingFace and swapping loaded models.
	/// </summary>
	public static class AiServerModels
	{
		/// <summary>The file name of the model currently loaded into <paramref name="state"/>, or null when nothing is loaded.</summary>
		public static string? LoadedGgufFile(ServerState state) =>
			string.IsNullOrEmpty(state.LoadedModelPath) ? null : Path.GetFileName(state.LoadedModelPath);

		/// <summary>
		/// Ensures a GGUF file exists in the local dotLLM models directory, downloading it from HuggingFace when missing.
		/// Returns the full path of the file.
		/// </summary>
		public static async Task<string> EnsureDownloadedAsync(
			string repoId, string fileName, ILogger logger, IProgress<(long BytesDownloaded, long? TotalBytes)>? progress = null, CancellationToken cancellationToken = default)
		{
			var modelsDir = HuggingFaceDownloader.DefaultModelsDirectory;
			var expectedPath = Path.Combine(modelsDir, repoId.Replace('/', Path.DirectorySeparatorChar), fileName);

			if (File.Exists(expectedPath))
				return expectedPath;

			logger.LogInformation("Downloading AI server model {ModelFile} from {Repo}", fileName, repoId);

			using var downloader = new HuggingFaceDownloader();
			var path = await downloader.DownloadFileAsync(repoId, fileName, progress: progress, cancellationToken: cancellationToken);
			logger.LogInformation("AI server model downloaded to {Path}", path);
			return path;
		}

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
