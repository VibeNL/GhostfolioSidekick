using GhostfolioSidekick.PortfolioViewer.WASM.Data.Models;
using GhostfolioSidekick.PortfolioViewer.WASM.Data.Services;
using Microsoft.AspNetCore.Mvc;

namespace GhostfolioSidekick.PortfolioViewer.ApiService.Controllers
{
	/// <summary>
	/// Account endpoints of the server data surface (split out of the former DataController — Sonar S6960):
	/// thin pass-through actions over the PortfolioViewer.WASM.Data services running against the server's
	/// SQLite database. Zero domain logic here — the WASM client maps responses back into its display models.
	/// All actions are bearer-token protected (Auth/DataApiAuth + the guard in Program.cs).
	///
	/// Route table (contract with the WASM client — keep predictable):
	///   GET /api/data/accounts?symbolFilter=                     — all accounts (AccountDto)
	///   GET /api/data/accounts/info                              — all accounts (AccountDto, ordered by name)
	///   GET /api/data/accounts/{accountId}                       — single account (AccountDto, null when missing)
	///   GET /api/data/accounts/value-history?start=&amp;end=      — per-account daily value history (cached)
	///   GET /api/data/accounts/min-date                          — earliest date with data
	///   GET /api/data/accounts/symbol-profiles?accountFilter=    — distinct symbols
	///   GET /api/data/tax-report                                 — yearly tax report rows (cached)
	/// </summary>
	[ApiController]
	[Route("api/data")]
	public class AccountsController(IAccountDataService accountDataService) : ControllerBase
	{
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
	}
}