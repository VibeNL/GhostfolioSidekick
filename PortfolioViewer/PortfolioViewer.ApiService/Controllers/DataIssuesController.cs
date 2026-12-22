using GhostfolioSidekick.PortfolioViewer.WASM.Data.Services;
using Microsoft.AspNetCore.Mvc;

namespace GhostfolioSidekick.PortfolioViewer.ApiService.Controllers
{
	/// <summary>
	/// Data-issues endpoint of the server data surface (split out of the former DataController — Sonar S6960):
	/// thin pass-through action over the PortfolioViewer.WASM.Data services running against the server's
	/// SQLite database. Zero domain logic here — the WASM client maps responses back into its display models.
	/// Bearer-token protected (Auth/DataApiAuth + the guard in Program.cs).
	///
	/// Route table (contract with the WASM client — keep predictable):
	///   GET /api/data/data-issues — activities without holdings
	/// </summary>
	[ApiController]
	[Route("api/data")]
	public class DataIssuesController(IDataIssuesService dataIssuesService) : ControllerBase
	{
		[HttpGet("data-issues")]
		public async Task<IActionResult> GetDataIssues(CancellationToken cancellationToken)
			=> Ok(await dataIssuesService.GetActivitiesWithoutHoldingsAsync(cancellationToken));
	}
}