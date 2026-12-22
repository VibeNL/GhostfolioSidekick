using System.Net.Http.Json;
using GhostfolioSidekick.PortfolioViewer.WASM.Data.Models;
using GhostfolioSidekick.PortfolioViewer.WASM.Data.Services;

namespace GhostfolioSidekick.PortfolioViewer.WASM.Services.ServerData
{
	/// <summary>HTTP implementation of <see cref="IPriceTargetsService"/> against /api/data.</summary>
	public sealed class ServerPriceTargetsService(HttpClient httpClient) : IPriceTargetsService
	{
		public async Task<List<PriceTargetDisplayModel>> GetPriceTargetsAsync(CancellationToken cancellationToken = default)
			=> await httpClient.GetFromJsonAsync<List<PriceTargetDisplayModel>>("api/data/price-targets", cancellationToken) ?? [];

		public async Task<PriceTargetDisplayModel?> GetPriceTargetForSymbolAsync(string symbol, CancellationToken cancellationToken = default)
			=> await httpClient.GetFromJsonAsync<PriceTargetDisplayModel>($"api/data/price-targets/{Uri.EscapeDataString(symbol)}", cancellationToken);

		public async Task<List<HoldingPriceTargetDisplayModel>> GetHoldingsPriceTargetsAsync(CancellationToken cancellationToken = default)
			=> await httpClient.GetFromJsonAsync<List<HoldingPriceTargetDisplayModel>>("api/data/holdings/price-targets", cancellationToken) ?? [];
	}
}