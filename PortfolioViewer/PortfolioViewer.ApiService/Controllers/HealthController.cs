using Microsoft.AspNetCore.Mvc;

namespace GhostfolioSidekick.PortfolioViewer.ApiService.Controllers
{
	/// <summary>
	/// Cheap availability probe for clients that have not synced yet. No DB access, no service
	/// dependencies — deliberately dependency-free so it stays cheap. Bearer-token protected via the
	/// DataApiAuth guard in Program.cs (path prefix /api/data).
	///
	/// Route (contract with the WASM client — keep predictable):
	///   GET /api/data/health — cheap availability probe (no DB access)
	/// </summary>
	[ApiController]
	[Route("api/data")]
	public class HealthController : ControllerBase
	{
		/// <summary>Cheap availability probe the client uses to detect server availability. No DB access.</summary>
		[HttpGet("health")]
		public IActionResult Health() => Ok(new { status = "ok" });
	}
}