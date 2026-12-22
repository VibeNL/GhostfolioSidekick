using GhostfolioSidekick.PortfolioViewer.WASM.Data.Models;
using GhostfolioSidekick.PortfolioViewer.WASM.Data.Services;
using GhostfolioSidekick.PortfolioViewer.WASM.Services.ServerData;

namespace GhostfolioSidekick.PortfolioViewer.WASM.Services
{
	/// <summary>
	/// Scope-aware decorator over the local and server data-issues services. Every method delegates to the
	/// source chosen once per scope by <see cref="IDataScopeSelector"/>.
	/// </summary>
	public sealed class DataIssuesServiceFallback(
		IDataScopeSelector scopeSelector,
		IDataIssuesService local,
		IDataIssuesService server) : IDataIssuesService
	{
		public Task<List<DataIssueDisplayModel>> GetActivitiesWithoutHoldingsAsync(CancellationToken cancellationToken = default)
			=> scopeSelector.UseServer ? server.GetActivitiesWithoutHoldingsAsync(cancellationToken) : local.GetActivitiesWithoutHoldingsAsync(cancellationToken);
	}
}