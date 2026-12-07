using DotLLM.HuggingFace;
using DotLLM.Server;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace GhostfolioSidekick.PortfolioViewer.ApiService.AiServer
{
	/// <summary>
	/// Starts the server-side LLM inference (dotLLM) at startup.
	/// </summary>
	public static class AiServerHost
	{
		/// <summary>
		/// Loads the configured model and returns a ready-to-serve state, or null on failure.
		/// Never throws: failures are logged as critical so the rest of the service keeps running without inference.
		/// </summary>
		public static ServerState? TryStart(IConfiguration configuration, ILogger logger)
		{
			var options = new AiServerOptions();
			configuration.GetSection(AiServerOptions.SectionName).Bind(options);

			try
			{
				var modelPath = EnsureModelDownloaded(options, logger);
				logger.LogInformation("Loading AI server model from {ModelPath}", modelPath);

				var state = ServerStartup.LoadModel(modelPath, new ServerOptions
				{
					Model = modelPath,
					Device = options.Device,
					ModelId = Path.GetFileNameWithoutExtension(options.ModelFile),
				});

				logger.LogInformation("AI server ready: OpenAI-compatible endpoints mapped under /v1");
				return state;
			}
			catch (Exception ex)
			{
				logger.LogCritical(ex, "Failed to start AI server; continuing without server-side inference");
				return null;
			}
		}

		private static string EnsureModelDownloaded(AiServerOptions options, ILogger logger)
		{
			var modelsDir = HuggingFaceDownloader.DefaultModelsDirectory;
			var repoDir = Path.Combine(modelsDir, options.ModelRepo.Replace('/', Path.DirectorySeparatorChar));
			var modelPath = Path.Combine(repoDir, options.ModelFile);

			if (File.Exists(modelPath))
				return modelPath;

			logger.LogInformation("Downloading AI server model {ModelFile} from {ModelRepo}", options.ModelFile, options.ModelRepo);

			// dotLLM's downloader always re-downloads, so only call it when the file is missing.
			var lastLoggedBucket = -1;
			var progress = new Progress<(long bytesDownloaded, long? totalBytes)>(p =>
			{
				if (p.Item2 is > 0)
				{
					var bucket = (int)(p.Item1 * 20 / p.Item2.Value); // log every 5%
					var previous = Interlocked.Exchange(ref lastLoggedBucket, bucket);
					if (previous < bucket)
						logger.LogInformation("AI server model download: {Percent}%", bucket * 5);
				}
			});

			using var downloader = new HuggingFaceDownloader();
			return downloader.DownloadFileAsync(options.ModelRepo, options.ModelFile, progress: progress).GetAwaiter().GetResult();
		}
	}
}
