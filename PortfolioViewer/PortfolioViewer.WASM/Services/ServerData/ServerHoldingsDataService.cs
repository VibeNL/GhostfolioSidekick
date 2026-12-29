using System.Net;
using System.Net.Http.Json;
using GhostfolioSidekick.PortfolioViewer.WASM.Data.Models;
using GhostfolioSidekick.PortfolioViewer.WASM.Data.Services;

namespace GhostfolioSidekick.PortfolioViewer.WASM.Services.ServerData
{
	/// <summary>
	/// HTTP implementation of <see cref="IHoldingsDataService"/> against /api/data. The server returns the
	/// same display models the pages use, so responses deserialize directly.
	/// </summary>
	public sealed class ServerHoldingsDataService(HttpClient httpClient) : IHoldingsDataService
	{
		public async Task<HoldingDisplayModel?> GetHoldingAsync(string symbol, CancellationToken cancellationToken = default)
		{
			// The server renders Ok(null) as 204 No Content with an EMPTY body for a missing holding,
			// which cannot be deserialized as JSON — check the status code before reading the content.
			using var response = await httpClient.GetAsync($"api/data/holdings/{Uri.EscapeDataString(symbol)}", cancellationToken);
			if (response.StatusCode == HttpStatusCode.NoContent)
				return null;

			response.EnsureSuccessStatusCode();
			return await response.Content.ReadFromJsonAsync<HoldingDisplayModel>(cancellationToken: cancellationToken);
		}

		public async Task<List<HoldingDisplayModel>> GetHoldingsAsync(CancellationToken cancellationToken = default)
			=> await httpClient.GetFromJsonAsync<List<HoldingDisplayModel>>("api/data/holdings", cancellationToken) ?? [];

		public async Task<List<HoldingDisplayModel>> GetHoldingsAsync(int accountId, CancellationToken cancellationToken = default)
			=> await httpClient.GetFromJsonAsync<List<HoldingDisplayModel>>($"api/data/holdings/account/{accountId}", cancellationToken) ?? [];

		public async Task<List<HoldingPriceHistoryPoint>> GetHoldingPriceHistoryAsync(
			string symbol,
			DateOnly startDate,
			DateOnly endDate,
			CancellationToken cancellationToken = default)
			=> await httpClient.GetFromJsonAsync<List<HoldingPriceHistoryPoint>>(
				$"api/data/holdings/{Uri.EscapeDataString(symbol)}/price-history?start={startDate:yyyy-MM-dd}&end={endDate:yyyy-MM-dd}",
				cancellationToken) ?? [];

		public async Task<Dictionary<string, List<HoldingPriceHistoryPoint>>> GetHoldingPriceHistoryBulkAsync(
			IEnumerable<string> symbols,
			DateOnly startDate,
			DateOnly endDate,
			CancellationToken cancellationToken = default)
		{
			// Repeated "symbols" query keys match the server's [FromQuery] string[]? binding.
			var parts = new List<string>(symbols.Select(symbol => $"symbols={Uri.EscapeDataString(symbol)}"))
			{
				$"start={startDate:yyyy-MM-dd}",
				$"end={endDate:yyyy-MM-dd}",
			};

			return await httpClient.GetFromJsonAsync<Dictionary<string, List<HoldingPriceHistoryPoint>>>(
				$"api/data/holdings/price-history/bulk?{string.Join("&", parts)}",
				cancellationToken) ?? [];
		}

		public async Task<List<PortfolioValueHistoryPoint>> GetPortfolioValueHistoryAsync(
			DateOnly startDate,
			DateOnly endDate,
			int? accountId,
			CancellationToken cancellationToken = default)
		{
			var accountQuery = accountId is null ? string.Empty : $"&accountId={accountId}";
			return await httpClient.GetFromJsonAsync<List<PortfolioValueHistoryPoint>>(
				$"api/data/portfolio-value-history?start={startDate:yyyy-MM-dd}&end={endDate:yyyy-MM-dd}{accountQuery}",
				cancellationToken) ?? [];
		}
	}
}