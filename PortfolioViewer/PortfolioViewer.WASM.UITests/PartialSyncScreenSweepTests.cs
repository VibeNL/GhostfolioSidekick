using GhostfolioSidekick.Tools.TestUtilities;

namespace PortfolioViewer.WASM.UITests;

/// <summary>
/// Post-sync screen sweep on the gRPC ROW-SYNC fallback path, including the PARTIAL (rows-since-marker)
/// branch. The dedicated factory instance disables the whole-database transfer via the production
/// Features:DatabaseTransfer:Enabled=false flag, so GET /api/data/database declines with 503 and the
/// client falls back to row-sync. Sync #1 (no marker yet) is a full row sync; sync #2 sees the persisted
/// lastSyncTime marker and takes the partial branch. Both syncs and every screen after them are asserted.
///
/// This class deliberately uses its own factory (decline seam) instead of the collection factory, so it
/// never toggles shared state: the collection fixture's host is simply never started.
/// </summary>
[Collection("UITests-Parallel-2")]
public class PartialSyncScreenSweepTests(CustomWebApplicationFactory fixture, BrowserFixture browserFixture) : PlaywrightTestBase(fixture, browserFixture)
{
	[Fact]
	public async Task AllScreens_ShouldRenderAfterPartialSyncViaRowSyncFallback()
	{
		Assert.True(await TestRetry.RunAsync(AllScreens_ShouldRenderAfterPartialSyncViaRowSyncFallback_Runnable), "Test failed after all retry attempts.");
	}

	private async Task AllScreens_ShouldRenderAfterPartialSyncViaRowSyncFallback_Runnable()
	{
		// Dedicated factory with the transfer endpoint declining (503) — mirrors the production kill
		// switch. Fresh temp SQLite DB + dynamic-port Kestrel; the collection fixture is untouched.
		await using var declinedFactory = new CustomWebApplicationFactory { DatabaseTransferEnabled = false };

		// Sync #1: transfer declines -> no lastSyncTime marker yet -> FULL row sync.
		await SetupAsync(declinedFactory.ServerAddress);

		AssertDeclineLogged();
		Assert.False(TransferCompletedLogged(),
			"The transfer path must NOT have completed while the endpoint declines — a completed transfer would mean the decline seam was bypassed.");

		// Sync #2: the marker from sync #1 exists -> PARTIAL (rows-since-marker) branch. No readiness
		// transition is expected (already synced), but settle any app-initiated reload just in case.
		await HomePage.ClickSyncAndWaitForCompletionAsync(ct: CancellationToken);
		await SettleAppInitiatedReloadAsync();

		AssertPartialSyncLogged();

		await ScreenSweep.SweepAllScreensAsync(Page!, "partial-sync", CancellationToken);
	}

	private void AssertDeclineLogged()
	{
		var logged = TestConsoleLogs.Any(entry => entry.Contains("falling back to row-based sync", StringComparison.OrdinalIgnoreCase));
		Assert.True(logged,
			"The client should have logged the transfer decline and row-sync fallback — no such log was captured. " +
			$"Browser console entries ({TestConsoleLogs.Count}): {string.Join(" | ", TestConsoleLogs.Take(30))}");
	}

	private bool TransferCompletedLogged()
		=> TestConsoleLogs.Any(entry => entry.Contains("Database snapshot transfer completed", StringComparison.OrdinalIgnoreCase));

	private void AssertPartialSyncLogged()
	{
		var logged = TestConsoleLogs.Any(entry => entry.Contains("Partial sync completed successfully", StringComparison.OrdinalIgnoreCase));
		Assert.True(logged,
			"The second sync should have taken the PARTIAL branch (marker present, transfer declined) and logged its completion. " +
			$"Browser console entries ({TestConsoleLogs.Count}): {string.Join(" | ", TestConsoleLogs.Take(30))}");
	}
}