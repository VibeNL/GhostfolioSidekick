namespace GhostfolioSidekick.PortfolioViewer.ApiService.AiServer
{
	/// <summary>
	/// Configuration for the server-side LLM inference. Bound to the "AiServer" section.
	/// Inference is delegated to an external OpenAI-compatible server (Ollama, llama.cpp's llama-server, ...);
	/// this service proxies its API under /v1 behind the app's bearer token.
	/// </summary>
	public sealed class AiServerOptions
	{
		/// <summary>Configuration section name.</summary>
		public const string SectionName = "AiServer";

		/// <summary>Base URL of the external inference server (e.g., http://llama-server:8080). Empty or missing disables server-side inference.</summary>
		public string BaseUrl { get; set; } = "";
	}
}
