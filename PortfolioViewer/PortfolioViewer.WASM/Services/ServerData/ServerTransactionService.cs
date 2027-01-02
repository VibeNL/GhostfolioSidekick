using System.Net.Http.Json;
using GhostfolioSidekick.PortfolioViewer.WASM.Data.Models;
using GhostfolioSidekick.PortfolioViewer.WASM.Data.Services;

namespace GhostfolioSidekick.PortfolioViewer.WASM.Services.ServerData
{
	/// <summary>
	/// HTTP implementation of <see cref="ITransactionService"/> against /api/data. The server binds
	/// [FromQuery] TransactionQueryParameters, so every filter/sort/page field is sent as a query value
	/// (transaction types repeat the key, matching list binding).
	/// </summary>
	public sealed class ServerTransactionService(HttpClient httpClient) : ITransactionService
	{
		public async Task<PaginatedTransactionResult> GetTransactionsPaginatedAsync(
			TransactionQueryParameters parameters,
			CancellationToken cancellationToken = default)
			=> await httpClient.GetFromJsonAsync<PaginatedTransactionResult>($"api/data/transactions?{BuildQuery(parameters)}", cancellationToken)
				?? new PaginatedTransactionResult();

		public async Task<List<string>> GetTransactionTypesAsync(CancellationToken cancellationToken = default)
			=> await httpClient.GetFromJsonAsync<List<string>>("api/data/transaction-types", cancellationToken) ?? [];

		private static string BuildQuery(TransactionQueryParameters parameters)
		{
			var parts = new List<string>
			{
				$"targetCurrency={parameters.TargetCurrency}",
				$"startDate={parameters.StartDate:yyyy-MM-dd}",
				$"endDate={parameters.EndDate:yyyy-MM-dd}",
				$"accountId={parameters.AccountId}",
				$"symbol={Uri.EscapeDataString(parameters.Symbol)}",
				$"searchText={Uri.EscapeDataString(parameters.SearchText)}",
				$"sortColumn={Uri.EscapeDataString(parameters.SortColumn)}",
				$"sortAscending={parameters.SortAscending.ToString().ToLowerInvariant()}",
				$"pageNumber={parameters.PageNumber}",
				$"pageSize={parameters.PageSize}",
			};

			parts.AddRange(parameters.TransactionTypes.Select(type => $"transactionTypes={Uri.EscapeDataString(type)}"));

			return string.Join("&", parts);
		}
	}
}