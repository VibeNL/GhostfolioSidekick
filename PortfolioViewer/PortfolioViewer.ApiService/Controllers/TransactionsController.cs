using GhostfolioSidekick.PortfolioViewer.WASM.Data.Models;
using GhostfolioSidekick.PortfolioViewer.WASM.Data.Services;
using Microsoft.AspNetCore.Mvc;

namespace GhostfolioSidekick.PortfolioViewer.ApiService.Controllers
{
	/// <summary>
	/// Transaction endpoints of the server data surface (split out of the former DataController — Sonar S6960):
	/// thin pass-through actions over the PortfolioViewer.WASM.Data services running against the server's
	/// SQLite database. Zero domain logic here — the WASM client maps responses back into its display models.
	/// All actions are bearer-token protected (Auth/DataApiAuth + the guard in Program.cs).
	///
	/// Route table (contract with the WASM client — keep predictable):
	///   GET /api/data/transactions        — paginated transactions ([FromQuery] TransactionQueryParameters; there is deliberately NO unpaginated path)
	///   GET /api/data/transaction-types   — distinct transaction types
	/// </summary>
	[ApiController]
	[Route("api/data")]
	public class TransactionsController(ITransactionService transactionService) : ControllerBase
	{
		[HttpGet("transactions")]
		public async Task<IActionResult> GetTransactions([FromQuery] TransactionQueryParameters parameters, CancellationToken cancellationToken)
			=> Ok(await transactionService.GetTransactionsPaginatedAsync(parameters, cancellationToken));

		[HttpGet("transaction-types")]
		public async Task<IActionResult> GetTransactionTypes(CancellationToken cancellationToken)
			=> Ok(await transactionService.GetTransactionTypesAsync(cancellationToken));
	}
}