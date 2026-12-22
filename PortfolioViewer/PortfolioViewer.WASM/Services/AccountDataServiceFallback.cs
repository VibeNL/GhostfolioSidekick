using GhostfolioSidekick.Model.Accounts;
using GhostfolioSidekick.PortfolioViewer.WASM.Data.Models;
using GhostfolioSidekick.PortfolioViewer.WASM.Data.Services;
using GhostfolioSidekick.PortfolioViewer.WASM.Services.ServerData;

namespace GhostfolioSidekick.PortfolioViewer.WASM.Services
{
	/// <summary>
	/// Scope-aware decorator over the local and server account data services. Every method delegates to
	/// the source chosen once per scope by <see cref="IDataScopeSelector"/>, so a single render can never
	/// mix local and server rows.
	/// </summary>
	public sealed class AccountDataServiceFallback(
		IDataScopeSelector scopeSelector,
		IAccountDataService local,
		IAccountDataService server) : IAccountDataService
	{
		public Task<List<Account>> GetAccountInfo()
			=> scopeSelector.UseServer ? server.GetAccountInfo() : local.GetAccountInfo();

		public Task<Account?> GetAccountByIdAsync(int accountId)
			=> scopeSelector.UseServer ? server.GetAccountByIdAsync(accountId) : local.GetAccountByIdAsync(accountId);

		public Task<List<AccountValueHistoryPoint>?> GetAccountValueHistoryAsync(
			DateOnly startDate,
			DateOnly endDate,
			CancellationToken cancellationToken = default)
			=> scopeSelector.UseServer
				? server.GetAccountValueHistoryAsync(startDate, endDate, cancellationToken)
				: local.GetAccountValueHistoryAsync(startDate, endDate, cancellationToken);

		public Task<DateOnly> GetMinDateAsync(CancellationToken cancellationToken = default)
			=> scopeSelector.UseServer ? server.GetMinDateAsync(cancellationToken) : local.GetMinDateAsync(cancellationToken);

		public Task<List<Account>> GetAccountsAsync(string? symbolFilter, CancellationToken cancellationToken = default)
			=> scopeSelector.UseServer
				? server.GetAccountsAsync(symbolFilter, cancellationToken)
				: local.GetAccountsAsync(symbolFilter, cancellationToken);

		public Task<List<string>> GetSymbolProfilesAsync(int? accountFilter, CancellationToken cancellationToken = default)
			=> scopeSelector.UseServer
				? server.GetSymbolProfilesAsync(accountFilter, cancellationToken)
				: local.GetSymbolProfilesAsync(accountFilter, cancellationToken);

		public Task<List<TaxReportRow>> GetTaxReportAsync(CancellationToken cancellationToken = default)
			=> scopeSelector.UseServer ? server.GetTaxReportAsync(cancellationToken) : local.GetTaxReportAsync(cancellationToken);
	}
}