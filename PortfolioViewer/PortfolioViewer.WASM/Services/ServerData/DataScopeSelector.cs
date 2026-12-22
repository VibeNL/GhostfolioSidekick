using GhostfolioSidekick.PortfolioViewer.WASM.Services;

namespace GhostfolioSidekick.PortfolioViewer.WASM.Services.ServerData
{
	/// <summary>
	/// Scoped sticky selector: the first access decides (LocalDataReady ? Local : Server) and the result is
	/// cached for the lifetime of the scope. SyncStateService is a singleton whose LocalDataReady is
	/// initialized before the app runs, so the first decision inside a page scope is already final.
	/// The decision is intentionally NOT re-evaluated later in the same scope: mid-render flips would mix
	/// sources. Sync completion reloads the app (new container, new scope, re-decided to Local).
	/// </summary>
	public sealed class DataScopeSelector(SyncStateService syncState) : IDataScopeSelector
	{
		private DataScope? _decidedScope;

		public DataScope Scope => _decidedScope ??= syncState.LocalDataReady ? DataScope.Local : DataScope.Server;

		public bool UseServer => Scope == DataScope.Server;
	}
}