using GhostfolioSidekick.PortfolioViewer.ApiService.Auth;
using Microsoft.AspNetCore.Http;

namespace GhostfolioSidekick.PortfolioViewer.ApiService.AiServer
{
	/// <summary>
	/// Bearer-token guard for the inference server surface (<c>/v1/*</c>): proxied chat completions and model management
	/// are resource-heavy, so they require the same access token as the rest of the app.
	/// </summary>
	public static class AiServerAuth
	{
		/// <summary>True for requests to the protected inference-server surface (/v1: proxied completions + model management). Case-insensitive, mirroring ASP.NET Core route matching.</summary>
		public static bool Protects(HttpRequest request) => request.Path.StartsWithSegments("/v1", StringComparison.OrdinalIgnoreCase);

		/// <summary>True when the request carries a Bearer token equal to the configured access token. The fixed-time comparison itself lives in Auth/BearerTokenAuth (shared with DataApiAuth — do not duplicate it here).</summary>
		public static bool IsAuthorized(HttpRequest request, string? configuredToken)
			=> BearerTokenAuth.IsAuthorized(request, configuredToken);
	}
}
