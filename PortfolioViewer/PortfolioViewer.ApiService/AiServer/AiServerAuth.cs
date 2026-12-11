using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Http;

namespace GhostfolioSidekick.PortfolioViewer.ApiService.AiServer
{
	/// <summary>
	/// Bearer-token guard for the dotLLM surface (<c>/v1/*</c>): inference and model management are resource-heavy
	/// (multi-GB downloads, shared model swaps), so they require the same access token as the rest of the app.
	/// </summary>
	public static class AiServerAuth
	{
		private const string BearerPrefix = "Bearer ";

		/// <summary>True for requests to the protected dotLLM surface (inference + model management).</summary>
		public static bool Protects(HttpRequest request) => request.Path.StartsWithSegments("/v1");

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
