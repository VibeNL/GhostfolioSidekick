using GhostfolioSidekick.PortfolioViewer.WASM.Data.Services;
using Microsoft.AspNetCore.Mvc;

namespace GhostfolioSidekick.PortfolioViewer.ApiService.Controllers
{
	/// <summary>
	/// Dividend endpoints of the server data surface (split out of the former DataController — Sonar S6960):
	/// thin pass-through actions over the PortfolioViewer.WASM.Data services running against the server's
	/// SQLite database. Zero domain logic here — the WASM client maps responses back into its display models.
	/// All actions are bearer-token protected (Auth/DataApiAuth + the guard in Program.cs).
	///
	/// Route table (contract with the WASM client — keep predictable):
	///   GET /api/data/dividends?start=&amp;end= — dividends, optional date range
	/// </summary>
	[ApiController]
	[Route("api/data")]
	public class DividendsController(IDividendsService dividendsService) : ControllerBase
	{
		[HttpGet("dividends")]
		public async Task<IActionResult> GetDividends([FromQuery] DateOnly? start, [FromQuery] DateOnly? end)
			=> Ok(await dividendsService.GetDividendsAsync(start, end));
	}
}