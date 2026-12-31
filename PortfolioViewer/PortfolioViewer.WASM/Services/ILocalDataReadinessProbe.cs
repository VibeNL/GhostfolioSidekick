namespace GhostfolioSidekick.PortfolioViewer.WASM.Services
{
	/// <summary>
	/// Determines whether the local SQLite database actually contains synced portfolio data. Used to
	/// validate the persisted last-sync marker at startup, because the marker (localStorage) and the
	/// database (IndexedDB) are persisted separately and can desync.
	/// </summary>
	public interface ILocalDataReadinessProbe
	{
		/// <summary>True when at least one core synced table has rows. False when the database is empty or unusable.</summary>
		Task<bool> HasSyncedDataAsync(CancellationToken cancellationToken = default);
	}
}