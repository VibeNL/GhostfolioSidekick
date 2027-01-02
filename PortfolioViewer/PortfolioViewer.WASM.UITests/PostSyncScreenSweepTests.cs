using GhostfolioSidekick.Tools.TestUtilities;

namespace PortfolioViewer.WASM.UITests;

/// <summary>
/// Post-sync screen sweep on the DEFAULT sync path: the whole-database transfer (GET /api/data/database).
/// The UITest factory serves the seeded database through the transfer endpoint, so SetupAsync's sync
/// exercises the snapshot-swap path; the browser console must then carry the transfer-completion log
/// proving that path actually ran (not the row-sync fallback). Every screen is then swept for a stable
/// render — see <see cref="ScreenSweep"/>.
/// </summary>
[Collection("UITests-Parallel-1")]
public class PostSyncScreenSweepTests(CustomWebApplicationFactory fixture, BrowserFixture browserFixture) : PlaywrightTestBase(fixture, browserFixture)
{
	[Fact]
	public async Task AllScreens_ShouldRenderAfterFullSyncViaDatabaseTransfer()
	{
		Assert.True(await TestRetry.RunAsync(AllScreens_ShouldRenderAfterFullSyncViaDatabaseTransfer_Runnable), "Test failed after all retry attempts.");
	}

	private async Task AllScreens_ShouldRenderAfterFullSyncViaDatabaseTransfer_Runnable()
	{
		await SetupAsync();

		// Prove the sync took the whole-database transfer path: DatabaseTransferService logs this at
		// Information level after the snapshot passed validation and was mirrored to IndexedDB.
		AssertTransferCompletedLogged();

		await ScreenSweep.SweepAllScreensAsync(Page!, "transfer-sync", CancellationToken);
	}

	private void AssertTransferCompletedLogged()
	{
		var logged = TestConsoleLogs.Any(entry => entry.Contains("Database snapshot transfer completed", StringComparison.OrdinalIgnoreCase));
		Assert.True(logged,
			"The sync should have completed via the whole-database transfer path — no 'Database snapshot transfer completed' log was captured. " +
			$"Browser console entries ({TestConsoleLogs.Count}): {string.Join(" | ", TestConsoleLogs.Take(30))}");
	}
}