using GhostfolioSidekick.PortfolioViewer.WASM.Data.Models;
using GhostfolioSidekick.PortfolioViewer.WASM.Data.Services;
using GhostfolioSidekick.PortfolioViewer.WASM.Services.ServerData;

namespace GhostfolioSidekick.PortfolioViewer.WASM.Services
{
	/// <summary>
	/// Scope-aware decorator over the local and server dividends services. Every method delegates to the
	/// source chosen once per scope by <see cref="IDataScopeSelector"/>.
	/// </summary>
	public sealed class DividendsServiceFallback(
		IDataScopeSelector scopeSelector,
		IDividendsService local,
		IDividendsService server) : IDividendsService
	{
		public Task<List<DividendModel>> GetDividendsAsync(DateOnly? startDate = null, DateOnly? endDate = null)
			=> scopeSelector.UseServer ? server.GetDividendsAsync(startDate, endDate) : local.GetDividendsAsync(startDate, endDate);
	}
}