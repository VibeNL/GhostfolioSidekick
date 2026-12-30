using Xunit;

namespace PortfolioViewer.WASM.UITests
{
	/// <summary>
	/// Base collection definition for UI tests. Each derived collection gets its own
	/// <see cref="CustomWebApplicationFactory"/> (unique temp SQLite DB) and <see cref="BrowserFixture"/>
	/// (its own Chromium instance), so separate collections run in parallel while tests inside one
	/// collection stay serial. Split test classes across multiple derived collections to speed up the
	/// suite; keep classes that share mutable server state in the same collection.
	/// </summary>
	public abstract class UiTestCollectionBase : ICollectionFixture<CustomWebApplicationFactory>, ICollectionFixture<BrowserFixture>
	{
		static UiTestCollectionBase()
		{
			// Clean old Playwright artifacts once before the run (idempotent across parallel collections).
			PlaywrightArtifactsCleanup.Cleanup();
		}
	}

	[CollectionDefinition("WebApplicationFactory", DisableParallelization = true)]
	public class WebApplicationFactoryCollection : UiTestCollectionBase
	{
		// Default serial collection. Tests that must not run concurrently with each other go here.
	}

	[CollectionDefinition("UITests-Parallel-1")]
	public class UITestsParallel1Collection : UiTestCollectionBase
	{
		// Parallel collection #1 — independent factory + browser; runs concurrently with collection #2.
	}

	[CollectionDefinition("UITests-Parallel-2")]
	public class UITestsParallel2Collection : UiTestCollectionBase
	{
		// Parallel collection #2.
	}
}
