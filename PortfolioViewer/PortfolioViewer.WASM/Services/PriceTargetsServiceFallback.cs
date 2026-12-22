using GhostfolioSidekick.PortfolioViewer.WASM.Data.Models;
using GhostfolioSidekick.PortfolioViewer.WASM.Data.Services;
using GhostfolioSidekick.PortfolioViewer.WASM.Services.ServerData;

namespace GhostfolioSidekick.PortfolioViewer.WASM.Services
{
	/// <summary>
	/// Scope-aware decorator over the local and server price-target services. Every method delegates to the
	/// source chosen once per scope by <see cref="IDataScopeSelector"/>.
	/// </summary>
	public sealed class PriceTargetsServiceFallback(
		IDataScopeSelector scopeSelector,
		IPriceTargetsService local,
		IPriceTargetsService server) : IPriceTargetsService
	{
		public Task<List<PriceTargetDisplayModel>> GetPriceTargetsAsync(CancellationToken cancellationToken = default)
			=> scopeSelector.UseServer ? server.GetPriceTargetsAsync(cancellationToken) : local.GetPriceTargetsAsync(cancellationToken);

		public Task<PriceTargetDisplayModel?> GetPriceTargetForSymbolAsync(string symbol, CancellationToken cancellationToken = default)
			=> scopeSelector.UseServer ? server.GetPriceTargetForSymbolAsync(symbol, cancellationToken) : local.GetPriceTargetForSymbolAsync(symbol, cancellationToken);

		public Task<List<HoldingPriceTargetDisplayModel>> GetHoldingsPriceTargetsAsync(CancellationToken cancellationToken = default)
			=> scopeSelector.UseServer ? server.GetHoldingsPriceTargetsAsync(cancellationToken) : local.GetHoldingsPriceTargetsAsync(cancellationToken);
	}
}