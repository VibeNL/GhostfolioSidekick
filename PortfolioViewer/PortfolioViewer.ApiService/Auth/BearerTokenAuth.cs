using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Http;

namespace GhostfolioSidekick.PortfolioViewer.ApiService.Auth
{
	/// <summary>
	/// Shared bearer-token guard: fixed-time comparison of the request's Authorization header against the
	/// configured access token. Used by AiServerAuth (/v1) and DataApiAuth (/api/data) — the comparison
	/// lives here once so no surface duplicates it.
	/// </summary>
	public static class BearerTokenAuth
	{
		private const string BearerPrefix = "Bearer ";

		/// <summary>True when the request carries a Bearer token equal to the configured access token.</summary>
		public static bool IsAuthorized(HttpRequest request, string? configuredToken)
		{
			if (string.IsNullOrEmpty(configuredToken))
				return false; // no token configured: nothing can match

			var header = request.Headers.Authorization.ToString();
			if (!header.StartsWith(BearerPrefix, StringComparison.Ordinal))
				return false;

			var provided = header[BearerPrefix.Length..].Trim();
			return CryptographicOperations.FixedTimeEquals(
				Encoding.UTF8.GetBytes(provided),
				Encoding.UTF8.GetBytes(configuredToken));
		}
	}
}