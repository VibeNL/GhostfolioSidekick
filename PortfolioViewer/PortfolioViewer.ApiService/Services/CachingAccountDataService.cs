using GhostfolioSidekick.Model.Accounts;
using GhostfolioSidekick.PortfolioViewer.WASM.Data.Models;
using GhostfolioSidekick.PortfolioViewer.WASM.Data.Services;
using Microsoft.Extensions.Caching.Memory;

namespace GhostfolioSidekick.PortfolioViewer.ApiService.Services
{
	/// <summary>
	/// Decorator adding short-TTL server-side caching to the heavy computations of IAccountDataService
	/// (value history is O(accounts × days) with a per-day loop; the tax report is years × accounts).
	/// Required for multi-user deployments: many concurrent unsynced clients would otherwise each
	/// recompute these against SQLite. Registered scoped around the scoped AccountDataService, so the
	/// singleton IMemoryCache is the only shared dependency (no captive-dependency issue).
	/// </summary>
	public sealed class CachingAccountDataService(IAccountDataService inner, IMemoryCache cache) : IAccountDataService
	{
		private static readonly TimeSpan CacheTtl = TimeSpan.FromSeconds(30);

		public Task<List<Account>> GetAccountInfo() => inner.GetAccountInfo();

		public Task<Account?> GetAccountByIdAsync(int accountId) => inner.GetAccountByIdAsync(accountId);

		public async Task<List<AccountValueHistoryPoint>?> GetAccountValueHistoryAsync(DateOnly startDate, DateOnly endDate, CancellationToken cancellationToken = default)
		{
			var key = $"accounts.value-history.{startDate:yyyy-MM-dd}.{endDate:yyyy-MM-dd}";
			if (cache.TryGetValue(key, out List<AccountValueHistoryPoint>? cached))
				return cached;

			var result = await inner.GetAccountValueHistoryAsync(startDate, endDate, cancellationToken);
			if (result != null)
				cache.Set(key, result, CacheTtl);

			return result;
		}

		public Task<DateOnly> GetMinDateAsync(CancellationToken cancellationToken = default) =>
			inner.GetMinDateAsync(cancellationToken);

		public Task<List<Account>> GetAccountsAsync(string? symbolFilter, CancellationToken cancellationToken = default) =>
			inner.GetAccountsAsync(symbolFilter, cancellationToken);

		public Task<List<string>> GetSymbolProfilesAsync(int? accountFilter, CancellationToken cancellationToken = default) =>
			inner.GetSymbolProfilesAsync(accountFilter, cancellationToken);

		public async Task<List<TaxReportRow>> GetTaxReportAsync(CancellationToken cancellationToken = default)
		{
			const string key = "accounts.tax-report";
			if (cache.TryGetValue(key, out List<TaxReportRow>? cached))
				return cached!;

			var result = await inner.GetTaxReportAsync(cancellationToken);
			cache.Set(key, result, CacheTtl);
			return result;
		}
	}
}