using System.Net.Http.Headers;
using Microsoft.JSInterop;

namespace GhostfolioSidekick.PortfolioViewer.WASM.AI.ServerInference
{
	/// <summary>
	/// Attaches the logged-in access token (stored by AuthenticationService under the same localStorage key) to every
	/// request, so the API service can authorize inference and model management.
	/// </summary>
	public sealed class AiServerBearerTokenHandler(IJSRuntime jsRuntime) : DelegatingHandler
	{
		private const string AuthTokenStorageKey = "authToken"; // must match AuthenticationService.StorageKey

		protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
		{
			try
			{
				var token = await jsRuntime.InvokeAsync<string?>("localStorage.getItem", AuthTokenStorageKey);
				if (!string.IsNullOrEmpty(token))
				{
					request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
				}
			}
			catch (Exception)
			{
				// No stored token (e.g. not logged in yet): send unauthenticated and let the server decide.
			}

			return await base.SendAsync(request, cancellationToken);
		}
	}
}
