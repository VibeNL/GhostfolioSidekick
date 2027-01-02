using System.Net.Http.Json;
using GhostfolioSidekick.PortfolioViewer.WASM.Data.Models;
using GhostfolioSidekick.PortfolioViewer.WASM.Data.Services;

namespace GhostfolioSidekick.PortfolioViewer.WASM.Services.ServerData
{
	/// <summary>HTTP implementation of <see cref="IDataIssuesService"/> against /api/data.</summary>
	public sealed class ServerDataIssuesService(HttpClient httpClient) : IDataIssuesService
	{
		public async Task<List<DataIssueDisplayModel>> GetActivitiesWithoutHoldingsAsync(CancellationToken cancellationToken = default)
			=> await httpClient.GetFromJsonAsync<List<DataIssueDisplayModel>>("api/data/data-issues", cancellationToken) ?? [];
	}
}