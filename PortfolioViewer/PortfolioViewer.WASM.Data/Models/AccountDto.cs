using GhostfolioSidekick.Model.Accounts;

namespace GhostfolioSidekick.PortfolioViewer.WASM.Data.Models
{
	/// <summary>
	/// Trimmed, wire-safe projection of the EF entity <see cref="Account"/>. The EF entity carries virtual
	/// navigation properties (Balance, Platform, Activities) that must never be serialized over the wire;
	/// the WASM pages (Accounts, AccountDetail, AccountYearSummary) only need the fields below.
	/// The server maps Account → AccountDto in AccountsController; the WASM client maps AccountDto back to Account.
	/// </summary>
	public class AccountDto
	{
		public int Id { get; init; }

		public required string Name { get; init; }

		public string? Comment { get; init; }

		public string? PlatformName { get; init; }

		public static AccountDto FromAccount(Account account) => new()
		{
			Id = account.Id,
			Name = account.Name,
			Comment = account.Comment,
			PlatformName = account.Platform?.Name,
		};
	}
}