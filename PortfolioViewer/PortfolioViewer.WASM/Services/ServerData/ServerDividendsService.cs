using System.Net.Http.Json;
using GhostfolioSidekick.PortfolioViewer.WASM.Data.Models;
using GhostfolioSidekick.PortfolioViewer.WASM.Data.Services;

namespace GhostfolioSidekick.PortfolioViewer.WASM.Services.ServerData
{
	/// <summary>HTTP implementation of <see cref="IDividendsService"/> against /api/data.</summary>
	public sealed class ServerDividendsService(HttpClient httpClient) : IDividendsService
	{
		public async Task<List<DividendModel>> GetDividendsAsync(DateOnly? startDate = null, DateOnly? endDate = null)
		{
			var parts = new List<string>();
			if (startDate is not null)
			{
				parts.Add($"start={startDate.Value:yyyy-MM-dd}");
			}

			if (endDate is not null)
			{
				parts.Add($"end={endDate.Value:yyyy-MM-dd}");
			}

			var query = parts.Count == 0 ? string.Empty : $"?{string.Join("&", parts)}";
			return await httpClient.GetFromJsonAsync<List<DividendModel>>($"api/data/dividends{query}") ?? [];
		}
	}
}