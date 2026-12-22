using GhostfolioSidekick.PortfolioViewer.WASM.Data.Models;
using GhostfolioSidekick.PortfolioViewer.WASM.Data.Services;
using Microsoft.AspNetCore.Mvc;

namespace GhostfolioSidekick.PortfolioViewer.ApiService.Controllers
{
	/// <summary>
	/// Server-side data surface for clients that have not synced yet: thin pass-through actions over the
	/// PortfolioViewer.WASM.Data services running against the server's SQLite database (the same DB the
	/// gRPC sync service syncs from). Zero domain logic here — the WASM client maps responses back into
	/// its display models. All actions are bearer-token protected (Auth/DataApiAuth + the guard in Program.cs).
	/// 
	/// Route table (contract with the WASM client — keep predictable):
	///   GET /api/data/health                                — cheap availability probe (no DB access)
	///   GET /api/data/accounts?symbolFilter=                — all accounts (AccountDto)
	///   GET /api/data/accounts/info                         — all accounts (AccountDto, ordered by name)
	///   GET /api/data/accounts/{accountId}                  — single account (AccountDto, null when missing)
	///   GET /api/data/accounts/value-history?start=&amp;end=   — per-account daily value history (cached)
	///   GET /api/data/accounts/min-date                     — earliest date with data
	///   GET /api/data/accounts/symbol-profiles?accountFilter= — distinct symbols
	///   GET /api/data/tax-report                            — yearly tax report rows (cached)
	///   GET /api/data/holdings                              — all holdings (cached)
	///   GET /api/data/holdings/account/{accountId}          — holdings filtered by account (cached)
	///   GET /api/data/holdings/{symbol}                     — single holding
	///   GET /api/data/holdings/{symbol}/price-history?start=&amp;end= — price history for one symbol (cached)
	///   GET /api/data/holdings/price-history/bulk?symbols=a&amp;symbols=b&amp;start=&amp;end= — bulk price history (cached)
	///   GET /api/data/portfolio-value-history?start=&amp;end=&amp;accountId= — portfolio time series (cached)
	///   GET /api/data/dividends?start=&amp;end=              — dividends, optional date range
	///   GET /api/data/transactions                          — paginated transactions ([FromQuery] TransactionQueryParameters; there is deliberately NO unpaginated path)
	///   GET /api/data/transaction-types                     — distinct transaction types
	///   GET /api/data/price-targets                         — all price targets
	///   GET /api/data/price-targets/{symbol}                — price target for one symbol
	///   GET /api/data/holdings/price-targets                — holdings joined with price targets, sorted by proximity
	///   GET /api/data/data-issues                           — activities without holdings
	/// </summary>
	[ApiController]
	[Route("api/data")]
	public class DataController(
		IAccountDataService accountDataService,
		IHoldingsDataService holdingsDataService,
		IDividendsService dividendsService,
		ITransactionService transactionService,
		IPriceTargetsService priceTargetsService,
		IDataIssuesService dataIssuesService) : ControllerBase
	{
		/// <summary>Cheap availability probe the client uses to detect server availability. No DB access.</summary>
		[HttpGet("health")]
		public IActionResult Health() => Ok(new { status = "ok" });

		[HttpGet("accounts")]
		public async Task<IActionResult> GetAccounts([FromQuery] string? symbolFilter, CancellationToken cancellationToken)
		{
			var accounts = await accountDataService.GetAccountsAsync(symbolFilter, cancellationToken);
			return Ok(accounts.Select(AccountDto.FromAccount).ToList());
		}

		[HttpGet("accounts/info")]
		public async Task<IActionResult> GetAccountInfo()
		{
			var accounts = await accountDataService.GetAccountInfo();
			return Ok(accounts.Select(AccountDto.FromAccount).ToList());
		}

		[HttpGet("accounts/{accountId:int}")]
		public async Task<IActionResult> GetAccountById(int accountId, CancellationToken cancellationToken)
		{
			var account = await accountDataService.GetAccountByIdAsync(accountId);
			return Ok(account is null ? null : AccountDto.FromAccount(account));
		}

		[HttpGet("accounts/value-history")]
		public async Task<IActionResult> GetAccountValueHistory([FromQuery] DateOnly start, [FromQuery] DateOnly end, CancellationToken cancellationToken)
			=> Ok(await accountDataService.GetAccountValueHistoryAsync(start, end, cancellationToken));

		[HttpGet("accounts/min-date")]
		public async Task<IActionResult> GetMinDate(CancellationToken cancellationToken)
			=> Ok(await accountDataService.GetMinDateAsync(cancellationToken));

		[HttpGet("accounts/symbol-profiles")]
		public async Task<IActionResult> GetSymbolProfiles([FromQuery] int? accountFilter, CancellationToken cancellationToken)
			=> Ok(await accountDataService.GetSymbolProfilesAsync(accountFilter, cancellationToken));

		[HttpGet("tax-report")]
		public async Task<IActionResult> GetTaxReport(CancellationToken cancellationToken)
			=> Ok(await accountDataService.GetTaxReportAsync(cancellationToken));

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

		[HttpGet("dividends")]
		public async Task<IActionResult> GetDividends([FromQuery] DateOnly? start, [FromQuery] DateOnly? end)
			=> Ok(await dividendsService.GetDividendsAsync(start, end));

		[HttpGet("transactions")]
		public async Task<IActionResult> GetTransactions([FromQuery] TransactionQueryParameters parameters, CancellationToken cancellationToken)
			=> Ok(await transactionService.GetTransactionsPaginatedAsync(parameters, cancellationToken));

		[HttpGet("transaction-types")]
		public async Task<IActionResult> GetTransactionTypes(CancellationToken cancellationToken)
			=> Ok(await transactionService.GetTransactionTypesAsync(cancellationToken));

		[HttpGet("price-targets")]
		public async Task<IActionResult> GetPriceTargets(CancellationToken cancellationToken)
			=> Ok(await priceTargetsService.GetPriceTargetsAsync(cancellationToken));

		[HttpGet("price-targets/{symbol}")]
		public async Task<IActionResult> GetPriceTargetForSymbol(string symbol, CancellationToken cancellationToken)
			=> Ok(await priceTargetsService.GetPriceTargetForSymbolAsync(symbol, cancellationToken));

		[HttpGet("holdings/price-targets")]
		public async Task<IActionResult> GetHoldingsPriceTargets(CancellationToken cancellationToken)
			=> Ok(await priceTargetsService.GetHoldingsPriceTargetsAsync(cancellationToken));

		[HttpGet("data-issues")]
		public async Task<IActionResult> GetDataIssues(CancellationToken cancellationToken)
			=> Ok(await dataIssuesService.GetActivitiesWithoutHoldingsAsync(cancellationToken));
	}
}