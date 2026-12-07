namespace GhostfolioSidekick.PortfolioViewer.ApiService.AiServer
{
	/// <summary>
	/// Configuration for the optional server-side LLM inference (dotLLM). Bound to the "AiServer" section.
	/// </summary>
	public sealed class AiServerOptions
	{
		/// <summary>Configuration section name.</summary>
		public const string SectionName = "AiServer";

		/// <summary>When true, the model is loaded at startup and OpenAI-compatible endpoints are mapped under /v1. Can also be enabled via the AI_SERVER_ENABLED environment variable.</summary>
		public bool Enabled { get; set; }

		/// <summary>HuggingFace repository that contains the GGUF model file.</summary>
		public string ModelRepo { get; set; } = "ggml-org/Qwen3-0.6B-GGUF";

		/// <summary>GGUF file name inside the repository. Downloaded on first start when missing.</summary>
		public string ModelFile { get; set; } = "Qwen3-0.6B-Q4_0.gguf";

		/// <summary>Inference device: "cpu", "gpu" or "gpu:N".</summary>
		public string Device { get; set; } = "cpu";
	}
}
