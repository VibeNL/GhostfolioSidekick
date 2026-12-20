namespace GhostfolioSidekick.AI.Common
{
	/// <summary>
	/// A selectable AI model from the Qwen3 family.
	/// </summary>
	/// <param name="Id">Stable identifier (the client-side MLC model id).</param>
	/// <param name="Label">Display label.</param>
	/// <param name="VramMb">Approximate GPU memory footprint in MB (client side).</param>
	/// <param name="GgufRepo">HuggingFace repository with the server-side GGUF equivalent.</param>
	/// <param name="GgufFile">GGUF file name inside <paramref name="GgufRepo"/> (server side).</param>
	public sealed record AiModelOption(string Id, string Label, int VramMb, string GgufRepo, string GgufFile);

	/// <summary>
	/// The models available for selection in the Sidekick Assistant, ordered largest (best quality) to smallest (lowest memory).
	/// Limited to the Qwen3 family: every option supports our prompt-based tool calling and JSON output mode.
	/// Each option lists both its client-side MLC model and the server-side GGUF equivalent, so one catalog serves both backends.
	/// </summary>
	public static class AiModelCatalog
	{
		public const string Auto = "auto";

		public static readonly IReadOnlyList<AiModelOption> Options =
		[
			new("Qwen3-4B-q4f32_1-MLC", "Qwen3 4B · best quality", 4327, "ggml-org/Qwen3-4B-GGUF", "Qwen3-4B-Q4_K_M.gguf"),
			new("Qwen3-1.7B-q4f32_1-MLC", "Qwen3 1.7B · balanced", 2635, "ggml-org/Qwen3-1.7B-GGUF", "Qwen3-1.7B-Q4_K_M.gguf"),
			// Q8_0: the repo offers no Q4_K_M for 0.6B; Q8_0 keeps quality high at a small size (llama.cpp also runs Q4_0 if preferred).
			new("Qwen3-0.6B-q4f32_1-MLC", "Qwen3 0.6B · lightweight", 1925, "ggml-org/Qwen3-0.6B-GGUF", "Qwen3-0.6B-Q8_0.gguf")
		];

		public static string DefaultId => Options[0].Id;

		public static bool IsKnown(string? id) => id == Auto || Find(id) != null;

		public static AiModelOption? Find(string? id) => id == null ? null : Options.FirstOrDefault(o => o.Id == id);

		/// <summary>
		/// Resolves a selection to the model the server should run: explicit selections are honored,
		/// Auto or unknown values fall back to the lightest model (server memory is not auto-probed).
		/// </summary>
		public static AiModelOption ResolveForServer(string? id) => Find(id) ?? Options[^1];

		/// <summary>
		/// Finds a catalog option by its server-side GGUF file name (case-insensitive), or null.
		/// </summary>
		public static AiModelOption? FindByGgufFile(string? ggufFile) => ggufFile == null ? null : Options.FirstOrDefault(o => o.GgufFile.Equals(ggufFile, StringComparison.OrdinalIgnoreCase));

		/// <summary>
		/// Finds a catalog option for a model id as reported by an inference server: matches a GGUF file name or a path ending in one
		/// (llama-server reports paths). Ollama-style tags match nothing, so callers fall back to the raw id.
		/// </summary>
		public static AiModelOption? FindByServerModel(string? serverModel)
		{
			if (serverModel is null)
			{
				return null;
			}

			var fileName = Path.GetFileName(serverModel.Replace('\\', '/'));
			return Options.FirstOrDefault(o =>
				o.GgufFile.Equals(serverModel, StringComparison.OrdinalIgnoreCase) ||
				o.GgufFile.Equals(fileName, StringComparison.OrdinalIgnoreCase));
		}

		/// <summary>
		/// The ordered preference ladder for a selection: the selected model first, then smaller models as fallbacks.
		/// Auto or an unknown value yields the full list (largest first).
		/// </summary>
		public static string[] PreferenceLadder(string? selectedId)
		{
			var start = 0;

			if (!string.IsNullOrWhiteSpace(selectedId) && selectedId != Auto)
			{
				for (var i = 0; i < Options.Count; i++)
				{
					if (Options[i].Id == selectedId)
					{
						start = i;
						break;
					}
				}
			}

			return Options.Skip(start).Select(o => o.Id).ToArray();
		}
	}
}
