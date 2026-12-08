namespace GhostfolioSidekick.PortfolioViewer.ApiService.AiServer
{
	/// <summary>
	/// Configuration for the server-side LLM inference (dotLLM). Bound to the "AiServer" section.
	/// </summary>
	public sealed class AiServerOptions
	{
		/// <summary>Configuration section name.</summary>
		public const string SectionName = "AiServer";

		/// <summary>Inference device: "cpu", "gpu" or "gpu:N".</summary>
		public string Device { get; set; } = "cpu";
	}
}
