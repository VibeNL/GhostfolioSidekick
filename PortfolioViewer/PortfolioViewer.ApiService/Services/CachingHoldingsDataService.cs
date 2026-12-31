using GhostfolioSidekick.PortfolioViewer.WASM.Data.Models;
using GhostfolioSidekick.PortfolioViewer.WASM.Data.Services;
using Microsoft.Extensions.Caching.Memory;

namespace GhostfolioSidekick.PortfolioViewer.ApiService.Services
{
	/// <summary>
	/// Decorator adding short-TTL server-side caching to the heavy computations of IHoldingsDataService
	/// (holdings lists and time-series are the largest payloads and the most expensive queries).
	/// Required for multi-user deployments: many concurrent unsynced clients would otherwise each
	/// recompute these against SQLite. Single-holding lookups are served from this decorator's cached
	/// holdings list — the inner service recomputes the ENTIRE portfolio (weights, gain/loss) per call.
	/// </summary>
	public sealed class CachingHoldingsDataService(IHoldingsDataService inner, IMemoryCache cache) : IHoldingsDataService
	{
		private static readonly TimeSpan CacheTtl = TimeSpan.FromSeconds(30);

		public async Task<HoldingDisplayModel?> GetHoldingAsync(string symbol, CancellationToken cancellationToken = default)
		{
			// Select from the cached holdings list instead of passing through: the inner single-holding
			// lookup internally recomputes the whole portfolio per request, so pass-through is expensive.
			// Case-insensitive on purpose: the server fallback is more forgiving than the local path
			// (pinned by CachingHoldingsDataService_GetHolding_IsServedFromCachedHoldingsList).
			var holdings = await GetHoldingsAsync(cancellationToken);
			return holdings.FirstOrDefault(holding => holding.Symbols is not null
				&& holding.Symbols.Any(symbolInHolding => string.Equals(symbolInHolding, symbol, StringComparison.OrdinalIgnoreCase)));
		}

		public async Task<List<HoldingDisplayModel>> GetHoldingsAsync(CancellationToken cancellationToken = default)
		{
			const string key = "holdings.all";
			if (cache.TryGetValue(key, out List<HoldingDisplayModel>? cached))
				return cached!;

			var result = await inner.GetHoldingsAsync(cancellationToken);
			cache.Set(key, result, CacheTtl);
			return result;
		}

		public async Task<List<HoldingDisplayModel>> GetHoldingsAsync(int accountId, CancellationToken cancellationToken = default)
		{
			var key = $"holdings.account.{accountId}";
			if (cache.TryGetValue(key, out List<HoldingDisplayModel>? cached))
				return cached!;

			var result = await inner.GetHoldingsAsync(accountId, cancellationToken);
			cache.Set(key, result, CacheTtl);
			return result;
		}

		public async Task<List<HoldingPriceHistoryPoint>> GetHoldingPriceHistoryAsync(string symbol, DateOnly startDate, DateOnly endDate, CancellationToken cancellationToken = default)
		{
			var key = $"holdings.price-history.{symbol}.{startDate:yyyy-MM-dd}.{endDate:yyyy-MM-dd}";
			if (cache.TryGetValue(key, out List<HoldingPriceHistoryPoint>? cached))
				return cached!;

			var result = await inner.GetHoldingPriceHistoryAsync(symbol, startDate, endDate, cancellationToken);
			cache.Set(key, result, CacheTtl);
			return result;
		}

		public async Task<Dictionary<string, List<HoldingPriceHistoryPoint>>> GetHoldingPriceHistoryBulkAsync(IEnumerable<string> symbols, DateOnly startDate, DateOnly endDate, CancellationToken cancellationToken = default)
		{
			// Normalize the symbol set so the same symbols in a different order share one cache entry.
			// Case-insensitive ordering matches GetHoldingAsync's forgiving server-side matching.
			var symbolKey = string.Join(',', symbols.OrderBy(s => s, StringComparer.OrdinalIgnoreCase));
			var key = $"holdings.price-history.bulk.{symbolKey}.{startDate:yyyy-MM-dd}.{endDate:yyyy-MM-dd}";
			if (cache.TryGetValue(key, out Dictionary<string, List<HoldingPriceHistoryPoint>>? cached))
				return cached!;

			var result = await inner.GetHoldingPriceHistoryBulkAsync(symbols, startDate, endDate, cancellationToken);
			cache.Set(key, result, CacheTtl);
			return result;
		}

		public async Task<List<PortfolioValueHistoryPoint>> GetPortfolioValueHistoryAsync(DateOnly startDate, DateOnly endDate, int? accountId, CancellationToken cancellationToken = default)
		{
			var key = $"holdings.portfolio-value-history.{startDate:yyyy-MM-dd}.{endDate:yyyy-MM-dd}.{accountId?.ToString() ?? "all"}";
			if (cache.TryGetValue(key, out List<PortfolioValueHistoryPoint>? cached))
				return cached!;

			var result = await inner.GetPortfolioValueHistoryAsync(startDate, endDate, accountId, cancellationToken);
			cache.Set(key, result, CacheTtl);
			return result;
		}
	}
}