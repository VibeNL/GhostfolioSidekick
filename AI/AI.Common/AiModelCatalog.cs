namespace GhostfolioSidekick.AI.Common
{
	/// <summary>
	/// A selectable AI model from the Qwen3 family.
	/// </summary>
	public sealed record AiModelOption(string Id, string Label, int VramMb);

	/// <summary>
	/// The models available for selection in the Sidekick Assistant, ordered largest (best quality) to smallest (lowest memory).
	/// Limited to the Qwen3 family: every option supports our prompt-based tool calling and JSON output mode.
	/// </summary>
	public static class AiModelCatalog
	{
		public const string Auto = "auto";

		public static readonly IReadOnlyList<AiModelOption> Options =
		[
			new("Qwen3-4B-q4f32_1-MLC", "Qwen3 4B · best quality", 4327),
			new("Qwen3-1.7B-q4f32_1-MLC", "Qwen3 1.7B · balanced", 2635),
			new("Qwen3-0.6B-q4f32_1-MLC", "Qwen3 0.6B · lightweight", 1925)
		];

		public static string DefaultId => Options[0].Id;

		public static bool IsKnown(string? id) => id == Auto || Find(id) != null;

		public static AiModelOption? Find(string? id) => id == null ? null : Options.FirstOrDefault(o => o.Id == id);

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
