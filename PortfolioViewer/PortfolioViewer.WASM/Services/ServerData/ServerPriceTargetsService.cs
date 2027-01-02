using System.Net;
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
		{
			// The server renders Ok(null) as 204 No Content with an EMPTY body for a missing price target,
			// which cannot be deserialized as JSON — check the status code before reading the content.
			using var response = await httpClient.GetAsync($"api/data/price-targets/{Uri.EscapeDataString(symbol)}", cancellationToken);
			if (response.StatusCode == HttpStatusCode.NoContent)
				return null;

			response.EnsureSuccessStatusCode();
			return await response.Content.ReadFromJsonAsync<PriceTargetDisplayModel>(cancellationToken: cancellationToken);
		}

		public async Task<List<HoldingPriceTargetDisplayModel>> GetHoldingsPriceTargetsAsync(CancellationToken cancellationToken = default)
			=> await httpClient.GetFromJsonAsync<List<HoldingPriceTargetDisplayModel>>("api/data/holdings/price-targets", cancellationToken) ?? [];
	}
}