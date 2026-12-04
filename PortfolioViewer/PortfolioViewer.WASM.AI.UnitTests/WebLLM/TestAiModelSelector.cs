using GhostfolioSidekick.AI.Common;
using GhostfolioSidekick.PortfolioViewer.WASM.AI.WebLLM;

namespace GhostfolioSidekick.PortfolioViewer.WASM.AI.UnitTests.WebLLM
{
	/// <summary>
	/// Test double for <see cref="IAiModelSelector"/>. The constructor argument is the preference ladder:
	/// first entry = selected model, remaining entries = fallbacks (mirrors production semantics).
	/// </summary>
	public class TestAiModelSelector : IAiModelSelector
	{
		private readonly string[] _ladder;

		public TestAiModelSelector(params string[] ladder)
		{
			_ladder = ladder.Length > 0 ? ladder : [AiModelCatalog.DefaultId];
		}

		public IReadOnlyList<AiModelOption> Options => AiModelCatalog.Options;

		public string SelectedId => _ladder[0];

		public Task<string> LoadSelectionAsync() => Task.FromResult(SelectedId);

		public Task SelectAsync(string id) => Task.CompletedTask;

		public Task<string[]> GetPreferenceLadderAsync() => Task.FromResult(_ladder);
	}
}
