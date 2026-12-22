namespace GhostfolioSidekick.PortfolioViewer.WASM.Services.ServerData
{
	/// <summary>
	/// Where portfolio data is read from within one DI scope.
	/// </summary>
	public enum DataScope
	{
		/// <summary>The locally synced SQLite database.</summary>
		Local,

		/// <summary>The server's /api/data surface (used only while local sync has never run).</summary>
		Server
	}

	/// <summary>
	/// Decides ONCE per DI scope whether the fallback data services read from the local database or the
	/// server, and caches that decision. Every decorator in the scope consults this selector, so a single
	/// render can never mix local and server rows (the forbidden partial-data failure). After a sync
	/// completes, the app force-reloads and the new scope re-decides to Local.
	/// </summary>
	public interface IDataScopeSelector
	{
		/// <summary>The cached scope decision for this scope.</summary>
		DataScope Scope { get; }

		/// <summary>True when this scope reads from the server.</summary>
		bool UseServer { get; }
	}
}