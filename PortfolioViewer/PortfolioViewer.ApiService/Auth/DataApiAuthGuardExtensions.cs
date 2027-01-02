using GhostfolioSidekick.Configuration;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace GhostfolioSidekick.PortfolioViewer.ApiService.Auth
{
	/// <summary>
	/// The /api/data bearer-token guard as a single reusable middleware, so the shipped pipeline
	/// (Program.cs) and its tests exercise the SAME code path. Extracted because a test that rebuilds
	/// the pipeline inline would keep passing even if Program.cs moved the guard after static files /
	/// the SPA fallback — precisely the regression the guard exists to prevent.
	/// </summary>
	public static class DataApiAuthGuardExtensions
	{
		/// <summary>
		/// Returns 401 for unauthenticated /api/data/* requests and never lets them fall through to
		/// static files / the SPA fallback. UNCONDITIONAL (independent of AI-inference configuration) —
		/// deliberately not AiServerAuth, whose /v1 predicate + AI-disabled 503 branch would wrongly
		/// reject /api/data when inference is unconfigured. Must be ordered BEFORE UseStaticFiles /
		/// MapFallbackToFile.
		/// </summary>
		public static IApplicationBuilder UseDataApiAuthGuard(this IApplicationBuilder app)
		{
			var dataApiSettings = app.ApplicationServices.GetRequiredService<IApplicationSettings>();
			return app.Use(async (context, next) =>
			{
				if (DataApiAuth.Protects(context.Request) && !DataApiAuth.IsAuthorized(context.Request, dataApiSettings.GhostfolioAccessToken))
				{
					context.Response.StatusCode = StatusCodes.Status401Unauthorized;

					// RFC 6750: a 401 from a bearer-protected resource should advertise the scheme,
					// so API consumers and probes know how to authenticate.
					context.Response.Headers.WWWAuthenticate = "Bearer";
					return;
				}

				await next();
			});
		}
	}
}