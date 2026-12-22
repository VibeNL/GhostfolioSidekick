using GhostfolioSidekick.PortfolioViewer.WASM.Data.Services;
using Microsoft.AspNetCore.Mvc;

namespace GhostfolioSidekick.PortfolioViewer.ApiService.Controllers
{
	/// <summary>
	/// Price-target endpoints of the server data surface (split out of the former DataController — Sonar S6960):
	/// thin pass-through actions over the PortfolioViewer.WASM.Data services running against the server's
	/// SQLite database. Zero domain logic here — the WASM client maps responses back into its display models.
	/// All actions are bearer-token protected (Auth/DataApiAuth + the guard in Program.cs).
	///
	/// Route table (contract with the WASM client — keep predictable):
	///   GET /api/data/price-targets            — all price targets
	///   GET /api/data/price-targets/{symbol}   — price target for one symbol
	///   GET /api/data/holdings/price-targets   — holdings joined with price targets, sorted by proximity
	/// </summary>
	[ApiController]
	[Route("api/data")]
	public class PriceTargetsController(IPriceTargetsService priceTargetsService) : ControllerBase
	{
		[HttpGet("price-targets")]
		public async Task<IActionResult> GetPriceTargets(CancellationToken cancellationToken)
			=> Ok(await priceTargetsService.GetPriceTargetsAsync(cancellationToken));

		[HttpGet("price-targets/{symbol}")]
		public async Task<IActionResult> GetPriceTargetForSymbol(string symbol, CancellationToken cancellationToken)
			=> Ok(await priceTargetsService.GetPriceTargetForSymbolAsync(symbol, cancellationToken));

		[HttpGet("holdings/price-targets")]
		public async Task<IActionResult> GetHoldingsPriceTargets(CancellationToken cancellationToken)
			=> Ok(await priceTargetsService.GetHoldingsPriceTargetsAsync(cancellationToken));
	}
}