using System.Net;
using System.Net.Http.Json;
using GhostfolioSidekick.Model.Accounts;
using GhostfolioSidekick.PortfolioViewer.WASM.Data.Models;
using GhostfolioSidekick.PortfolioViewer.WASM.Data.Services;

namespace GhostfolioSidekick.PortfolioViewer.WASM.Services.ServerData
{
	/// <summary>
	/// HTTP implementation of <see cref="IAccountDataService"/> against /api/data. The server returns
	/// <see cref="AccountDto"/> for account endpoints (EF virtual nav props must not serialize); this class
	/// maps each dto back to the display fields the pages need (Id, Name, Comment, Platform name).
	/// </summary>
	public sealed class ServerAccountDataService(HttpClient httpClient) : IAccountDataService
	{
		public async Task<List<Account>> GetAccountInfo()
		{
			var accounts = await httpClient.GetFromJsonAsync<List<AccountDto>>("api/data/accounts/info");
			return accounts?.Select(ToAccount).ToList() ?? [];
		}

		public async Task<Account?> GetAccountByIdAsync(int accountId)
		{
			// The server renders Ok(null) as 204 No Content with an EMPTY body for a missing account,
			// which cannot be deserialized as JSON — check the status code before reading the content.
			using var response = await httpClient.GetAsync($"api/data/accounts/{accountId}");
			if (response.StatusCode == HttpStatusCode.NoContent)
				return null;

			response.EnsureSuccessStatusCode();
			var account = await response.Content.ReadFromJsonAsync<AccountDto>();
			return account is null ? null : ToAccount(account);
		}

		public async Task<List<AccountValueHistoryPoint>?> GetAccountValueHistoryAsync(
			DateOnly startDate,
			DateOnly endDate,
			CancellationToken cancellationToken = default)
			=> await httpClient.GetFromJsonAsync<List<AccountValueHistoryPoint>>(
				$"api/data/accounts/value-history?start={startDate:yyyy-MM-dd}&end={endDate:yyyy-MM-dd}",
				cancellationToken);

		public async Task<DateOnly> GetMinDateAsync(CancellationToken cancellationToken = default)
			=> await httpClient.GetFromJsonAsync<DateOnly>("api/data/accounts/min-date", cancellationToken);

		public async Task<List<Account>> GetAccountsAsync(string? symbolFilter, CancellationToken cancellationToken = default)
		{
			var query = string.IsNullOrEmpty(symbolFilter) ? string.Empty : $"?symbolFilter={Uri.EscapeDataString(symbolFilter)}";
			var accounts = await httpClient.GetFromJsonAsync<List<AccountDto>>($"api/data/accounts{query}", cancellationToken);
			return accounts?.Select(ToAccount).ToList() ?? [];
		}

		public async Task<List<string>> GetSymbolProfilesAsync(int? accountFilter, CancellationToken cancellationToken = default)
		{
			var query = accountFilter is null ? string.Empty : $"?accountFilter={accountFilter}";
			return await httpClient.GetFromJsonAsync<List<string>>($"api/data/accounts/symbol-profiles{query}", cancellationToken) ?? [];
		}

		public async Task<List<TaxReportRow>> GetTaxReportAsync(CancellationToken cancellationToken = default)
			=> await httpClient.GetFromJsonAsync<List<TaxReportRow>>("api/data/tax-report", cancellationToken) ?? [];

		private static Account ToAccount(AccountDto dto) => new(dto.Name)
		{
			Id = dto.Id,
			Comment = dto.Comment,
			Platform = dto.PlatformName is null ? null : new Platform(dto.PlatformName),
		};
	}
}