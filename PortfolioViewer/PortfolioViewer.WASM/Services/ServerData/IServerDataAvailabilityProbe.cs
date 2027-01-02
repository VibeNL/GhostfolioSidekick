namespace GhostfolioSidekick.PortfolioViewer.WASM.Services.ServerData
{
	/// <summary>
	/// Probes the server's cheap /api/data/health endpoint (no DB access) so the readiness gate can tell
	/// "server reachable" from "server unreachable" while local data is not ready.
	/// </summary>
	public interface IServerDataAvailabilityProbe
	{
		Task<bool> IsAvailableAsync(CancellationToken cancellationToken = default);
	}
}