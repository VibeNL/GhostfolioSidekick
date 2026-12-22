using Microsoft.AspNetCore.Http;

namespace GhostfolioSidekick.PortfolioViewer.ApiService.Auth
{
	/// <summary>
	/// Bearer-token guard for the server data surface (<c>/api/data/*</c>). Kept separate from AiServerAuth
	/// on purpose: AiServerAuth's /v1 predicate plus the AI-disabled 503 branch would wrongly reject
	/// /api/data when AI inference is unconfigured. The data guard runs unconditionally (see Program.cs).
	/// </summary>
	public static class DataApiAuth
	{
		/// <summary>True for requests to the server data surface (/api/data). Case-insensitive, mirroring ASP.NET Core route matching.</summary>
		public static bool Protects(HttpRequest request) => request.Path.StartsWithSegments("/api/data", StringComparison.OrdinalIgnoreCase);

		/// <summary>True when the request carries a Bearer token equal to the configured access token (fixed-time comparison shared via BearerTokenAuth).</summary>
		public static bool IsAuthorized(HttpRequest request, string? configuredToken)
			=> BearerTokenAuth.IsAuthorized(request, configuredToken);
	}
}