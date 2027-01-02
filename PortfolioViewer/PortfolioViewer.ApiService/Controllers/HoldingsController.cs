using GhostfolioSidekick.PortfolioViewer.WASM.Data.Services;
using Microsoft.AspNetCore.Mvc;

namespace GhostfolioSidekick.PortfolioViewer.ApiService.Controllers
{
	/// <summary>
	/// Holdings endpoints of the server data surface (split out of the former DataController — Sonar S6960):
	/// thin pass-through actions over the PortfolioViewer.WASM.Data services running against the server's
	/// SQLite database. Zero domain logic here — the WASM client maps responses back into its display models.
	/// All actions are bearer-token protected (Auth/DataApiAuth + the guard in Program.cs).
	///
	/// Route table (contract with the WASM client — keep predictable):
	///   GET /api/data/holdings                                   — all holdings (cached)
	///   GET /api/data/holdings/account/{accountId}               — holdings filtered by account (cached)
	///   GET /api/data/holdings/{symbol}                          — single holding
	///   GET /api/data/holdings/{symbol}/price-history?start=&amp;end= — price history for one symbol (cached)
	///   GET /api/data/holdings/price-history/bulk?symbols=a&amp;symbols=b&amp;start=&amp;end= — bulk price history (cached)
	///   GET /api/data/portfolio-value-history?start=&amp;end=&amp;accountId= — portfolio time series (cached)
	/// </summary>
	[ApiController]
	[Route("api/data")]
	public class HoldingsController(IHoldingsDataService holdingsDataService) : ControllerBase
	{
		[HttpGet("holdings")]
		public async Task<IActionResult> GetHoldings(CancellationToken cancellationToken)
			=> Ok(await holdingsDataService.GetHoldingsAsync(cancellationToken));

		[HttpGet("holdings/account/{accountId:int}")]
		public async Task<IActionResult> GetHoldingsByAccount(int accountId, CancellationToken cancellationToken)
			=> Ok(await holdingsDataService.GetHoldingsAsync(accountId, cancellationToken));

		[HttpGet("holdings/{symbol}")]
		public async Task<IActionResult> GetHolding(string symbol, CancellationToken cancellationToken)
			=> Ok(await holdingsDataService.GetHoldingAsync(symbol, cancellationToken));

		[HttpGet("holdings/{symbol}/price-history")]
		public async Task<IActionResult> GetHoldingPriceHistory(string symbol, [FromQuery] DateOnly start, [FromQuery] DateOnly end, CancellationToken cancellationToken)
			=> Ok(await holdingsDataService.GetHoldingPriceHistoryAsync(symbol, start, end, cancellationToken));

		[HttpGet("holdings/price-history/bulk")]
		public async Task<IActionResult> GetHoldingPriceHistoryBulk([FromQuery] string[]? symbols, [FromQuery] DateOnly start, [FromQuery] DateOnly end, CancellationToken cancellationToken)
			=> Ok(await holdingsDataService.GetHoldingPriceHistoryBulkAsync(symbols ?? [], start, end, cancellationToken));

		[HttpGet("portfolio-value-history")]
		public async Task<IActionResult> GetPortfolioValueHistory([FromQuery] DateOnly start, [FromQuery] DateOnly end, [FromQuery] int? accountId, CancellationToken cancellationToken)
			=> Ok(await holdingsDataService.GetPortfolioValueHistoryAsync(start, end, accountId, cancellationToken));
	}
}