namespace GhostfolioSidekick.PortfolioViewer.WASM.Clients
{
	/// <summary>
	/// Minimal seam over <see cref="PortfolioClient"/>'s sync capability so the singleton
	/// <see cref="Services.SyncOrchestrator"/> can be unit-tested with a mock and resolve the
	/// (scoped) concrete client per sync run from an <see cref="IServiceScopeFactory"/>.
	/// </summary>
	public interface ISyncClient
	{
		Task SyncPortfolio(IProgress<(string action, int progress)>? progress, bool forceFullSync, CancellationToken cancellationToken = default);
	}
}