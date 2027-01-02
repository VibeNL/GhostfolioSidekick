namespace GhostfolioSidekick.PortfolioViewer.WASM.Services.ServerData
{
	/// <summary>
	/// Health probe against /api/data/health. Never throws for an independent failure: any transport
	/// failure, non-success status, or client misconfiguration reports "not available", which keeps the
	/// gate on its error panel with the Sync-now affordance. The caller's own cancellation still
	/// propagates so an aborted circuit does not keep running.
	/// </summary>
	public sealed class ServerDataAvailabilityProbe(
		IHttpClientFactory httpClientFactory,
		ILogger<ServerDataAvailabilityProbe> logger) : IServerDataAvailabilityProbe
	{
		public async Task<bool> IsAvailableAsync(CancellationToken cancellationToken = default)
		{
			try
			{
				using var response = await httpClientFactory.CreateClient(ServerDataClient.ClientName)
					.GetAsync("api/data/health", cancellationToken);

				return response.IsSuccessStatusCode;
			}
			catch (Exception ex)
			{
				// The caller's own cancellation must propagate: only an independent failure (unreachable
				// server, unrelated token, malformed request) means "not available".
				if (cancellationToken.IsCancellationRequested)
				{
					throw;
				}

				logger.LogDebug(ex, "Server data health probe failed");
				return false;
			}
		}
	}
}