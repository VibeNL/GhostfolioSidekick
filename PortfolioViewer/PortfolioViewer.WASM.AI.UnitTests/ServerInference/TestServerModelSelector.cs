using GhostfolioSidekick.PortfolioViewer.WASM.AI.ServerInference;

namespace GhostfolioSidekick.PortfolioViewer.WASM.AI.UnitTests.ServerInference
{
	/// <summary>
	/// Test double for <see cref="IAiServerModelSelector"/>: an in-memory selection ("", i.e. Auto, by default) that tests read back via <see cref="SelectedId"/>.
	/// </summary>
	public class TestServerModelSelector : IAiServerModelSelector
	{
		private string selectedId;

		public TestServerModelSelector(string selectedId = "")
		{
			this.selectedId = selectedId;
		}

		public string SelectedId => selectedId;

		public Task<string> LoadSelectionAsync() => Task.FromResult(selectedId);

		public Task SelectAsync(string id)
		{
			selectedId = id?.Trim() ?? "";
			return Task.CompletedTask;
		}
	}
}