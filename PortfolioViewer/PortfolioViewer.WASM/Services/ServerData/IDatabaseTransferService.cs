namespace GhostfolioSidekick.PortfolioViewer.WASM.Services.ServerData
{
	/// <summary>
	/// One-request database-snapshot sync: downloads the server's GZIP-compressed SQLite database and
	/// swaps it into the local browser database file, replacing the many-round-trip gRPC row sync on
	/// slow mobile links.
	/// </summary>
	public interface IDatabaseTransferService
	{
		/// <summary>
		/// Attempts to replace the local database file with the server's snapshot. Expected transfer
		/// failures (endpoint missing, broken payload, failed validation) never throw: the previous
		/// database is restored and false is returned so the caller can fall back to row-based sync.
		/// </summary>
		/// <returns>true when the local database was replaced and validated; false when the caller
		/// should fall back to the gRPC row-sync path.</returns>
		Task<bool> TryTransferDatabaseAsync(IProgress<(string action, int progress)>? progress, CancellationToken cancellationToken);
	}
}