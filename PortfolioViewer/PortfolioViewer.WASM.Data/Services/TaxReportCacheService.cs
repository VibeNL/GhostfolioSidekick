using GhostfolioSidekick.PortfolioViewer.WASM.Data.Models;

namespace GhostfolioSidekick.PortfolioViewer.WASM.Data.Services
{
	/// <summary>
	/// Caches the tax report result for the current calendar day.
	/// On the Blazor WASM client this is registered as a singleton (the result survives page navigation
	/// within the app lifetime). On the API server it MUST be registered scoped: the day-long validity
	/// would otherwise outlive the 30s CachingAccountDataService decorator and keep serving a day-old
	/// tax report after an import/DB refresh.
	/// </summary>
	public sealed class TaxReportCacheService : ITaxReportCacheService
	{
		public List<TaxReportRow>? CachedResult { get; private set; }
		public DateOnly CachedAt { get; private set; }

		public bool IsValid =>
			CachedResult != null && CachedAt == DateOnly.FromDateTime(DateTime.Today);

		public void Store(List<TaxReportRow> result)
		{
			CachedResult = result;
			CachedAt = DateOnly.FromDateTime(DateTime.Today);
		}

		/// <summary>Test seam: store a result as if it had been cached on <paramref name="cachedAt"/>, so the
		/// day-boundary validity (invalid once the calendar day rolls over) is observable without a clock
		/// injection or waiting for midnight.</summary>
		internal void StoreAsOf(List<TaxReportRow> result, DateOnly cachedAt)
		{
			CachedResult = result;
			CachedAt = cachedAt;
		}

		public void Invalidate()
		{
			CachedResult = null;
		}
	}
}
