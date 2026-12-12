using DotLLM.HuggingFace;

namespace GhostfolioSidekick.PortfolioViewer.ApiService.AiServer
{
	/// <summary>
	/// Access to the local dotLLM model store: lists downloaded GGUF files and ensures a file is present, downloading it from HuggingFace when missing.
	/// </summary>
	public interface IGgufModelStore
	{
		/// <summary>The GGUF files already downloaded in the local models directory.</summary>
		IReadOnlyList<LocalModel> ListLocalModels();

		/// <summary>
		/// Ensures a GGUF file exists in the local dotLLM models directory, downloading it from HuggingFace when missing.
		/// Returns the full path of the file.
		/// </summary>
		Task<string> EnsureDownloadedAsync(string repoId, string fileName, ILogger logger, IProgress<(long BytesDownloaded, long? TotalBytes)>? progress = null, CancellationToken cancellationToken = default);
	}

	/// <summary>
	/// The HuggingFace-backed implementation of <see cref="IGgufModelStore"/>.
	/// </summary>
	public sealed class GgufModelStore : IGgufModelStore
	{
		public IReadOnlyList<LocalModel> ListLocalModels() => HuggingFaceDownloader.ListLocalModels();

		public async Task<string> EnsureDownloadedAsync(string repoId, string fileName, ILogger logger, IProgress<(long BytesDownloaded, long? TotalBytes)>? progress = null, CancellationToken cancellationToken = default)
		{
			// Match on the downloader's own inventory rather than a computed path: dotLLM may lay files out differently across versions.
			var existing = ListLocalModels().FirstOrDefault(m => m.RepoId.Equals(repoId, StringComparison.OrdinalIgnoreCase) && m.Filename == fileName);
			if (existing is not null)
				return existing.FullPath;

			logger.LogInformation("Downloading AI server model {ModelFile} from {Repo}", fileName, repoId);

			using var downloader = new HuggingFaceDownloader();
			var path = await downloader.DownloadFileAsync(repoId, fileName, progress: progress, cancellationToken: cancellationToken);
			logger.LogInformation("AI server model downloaded to {Path}", path);
			return path;
		}
	}
}
