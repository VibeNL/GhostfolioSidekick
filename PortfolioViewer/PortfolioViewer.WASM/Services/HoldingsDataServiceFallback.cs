using GhostfolioSidekick.PortfolioViewer.WASM.Data.Models;
using GhostfolioSidekick.PortfolioViewer.WASM.Data.Services;
using GhostfolioSidekick.PortfolioViewer.WASM.Services.ServerData;

namespace GhostfolioSidekick.PortfolioViewer.WASM.Services
{
	/// <summary>
	/// Scope-aware decorator over the local and server holdings data services. Every method delegates to
	/// the source chosen once per scope by <see cref="IDataScopeSelector"/>, so a single render can never
	/// mix local and server rows.
	/// </summary>
	public sealed class HoldingsDataServiceFallback(
		IDataScopeSelector scopeSelector,
		IHoldingsDataService local,
		IHoldingsDataService server) : IHoldingsDataService
	{
		public Task<HoldingDisplayModel?> GetHoldingAsync(string symbol, CancellationToken cancellationToken = default)
			=> scopeSelector.UseServer ? server.GetHoldingAsync(symbol, cancellationToken) : local.GetHoldingAsync(symbol, cancellationToken);

		public Task<List<HoldingDisplayModel>> GetHoldingsAsync(CancellationToken cancellationToken = default)
			=> scopeSelector.UseServer ? server.GetHoldingsAsync(cancellationToken) : local.GetHoldingsAsync(cancellationToken);

		public Task<List<HoldingDisplayModel>> GetHoldingsAsync(int accountId, CancellationToken cancellationToken = default)
			=> scopeSelector.UseServer ? server.GetHoldingsAsync(accountId, cancellationToken) : local.GetHoldingsAsync(accountId, cancellationToken);

		public Task<List<HoldingPriceHistoryPoint>> GetHoldingPriceHistoryAsync(
			string symbol,
			DateOnly startDate,
			DateOnly endDate,
			CancellationToken cancellationToken = default)
			=> scopeSelector.UseServer
				? server.GetHoldingPriceHistoryAsync(symbol, startDate, endDate, cancellationToken)
				: local.GetHoldingPriceHistoryAsync(symbol, startDate, endDate, cancellationToken);

		public Task<Dictionary<string, List<HoldingPriceHistoryPoint>>> GetHoldingPriceHistoryBulkAsync(
			IEnumerable<string> symbols,
			DateOnly startDate,
			DateOnly endDate,
			CancellationToken cancellationToken = default)
			=> scopeSelector.UseServer
				? server.GetHoldingPriceHistoryBulkAsync(symbols, startDate, endDate, cancellationToken)
				: local.GetHoldingPriceHistoryBulkAsync(symbols, startDate, endDate, cancellationToken);

		public Task<List<PortfolioValueHistoryPoint>> GetPortfolioValueHistoryAsync(
			DateOnly startDate,
			DateOnly endDate,
			int? accountId,
			CancellationToken cancellationToken = default)
			=> scopeSelector.UseServer
				? server.GetPortfolioValueHistoryAsync(startDate, endDate, accountId, cancellationToken)
				: local.GetPortfolioValueHistoryAsync(startDate, endDate, accountId, cancellationToken);
	}
}