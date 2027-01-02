namespace GhostfolioSidekick.PortfolioViewer.WASM.Services.ServerData
{
	/// <summary>
	/// Named HttpClient for the server-side data surface (<c>/api/data</c>). The BaseAddress is the ApiService
	/// origin (same as the unnamed default client configured in Program.cs) and the bearer token is attached by
	/// <c>AiServerBearerTokenHandler</c> registered via <c>AddHttpMessageHandler</c> — never
	/// <c>ConfigurePrimaryHttpMessageHandler</c> (a DelegatingHandler as the primary handler has a null
	/// InnerHandler and every request throws net_http_handler_not_assigned).
	/// </summary>
	public static class ServerDataClient
	{
		public const string ClientName = "server-data";
	}
}