using GhostfolioSidekick.PortfolioViewer.WASM.Data.Models;
using GhostfolioSidekick.PortfolioViewer.WASM.Data.Services;
using GhostfolioSidekick.PortfolioViewer.WASM.Services.ServerData;

namespace GhostfolioSidekick.PortfolioViewer.WASM.Services
{
	/// <summary>
	/// Scope-aware decorator over the local and server transaction services. Every method delegates to the
	/// source chosen once per scope by <see cref="IDataScopeSelector"/>.
	/// </summary>
	public sealed class TransactionServiceFallback(
		IDataScopeSelector scopeSelector,
		ITransactionService local,
		ITransactionService server) : ITransactionService
	{
		public Task<PaginatedTransactionResult> GetTransactionsPaginatedAsync(
			TransactionQueryParameters parameters,
			CancellationToken cancellationToken = default)
			=> scopeSelector.UseServer
				? server.GetTransactionsPaginatedAsync(parameters, cancellationToken)
				: local.GetTransactionsPaginatedAsync(parameters, cancellationToken);

		public Task<List<string>> GetTransactionTypesAsync(CancellationToken cancellationToken = default)
			=> scopeSelector.UseServer ? server.GetTransactionTypesAsync(cancellationToken) : local.GetTransactionTypesAsync(cancellationToken);
	}
}