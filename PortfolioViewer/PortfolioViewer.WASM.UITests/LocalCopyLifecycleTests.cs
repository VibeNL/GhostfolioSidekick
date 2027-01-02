using GhostfolioSidekick.Tools.TestUtilities;
using Microsoft.Playwright;

namespace PortfolioViewer.WASM.UITests;

/// <summary>
/// Verifies the local-copy lifecycle end to end in a real browser: after a sync via the whole-database
/// transfer, the swapped database must be mirrored into IndexedDB, and a full page reload (which wipes
/// the in-memory MEMFS filesystem) must restore it from IndexedDB so the app keeps using the local copy.
/// This is the exact chain that failed in production ("No data synced yet" after sync): a missing or
/// empty IndexedDB record leaves the client with no local database at every subsequent start.
/// </summary>
[Collection("UITests-Parallel-1")]
public class LocalCopyLifecycleTests(CustomWebApplicationFactory fixture, BrowserFixture browserFixture) : PlaywrightTestBase(fixture, browserFixture)
{
	// Reads the mirrored SQLite record from the SqliteStorage/Files object store (key 'database').
	// Returns the byte length of the stored file, or -1 when the store/record is missing.
	private const string ReadMirroredRecordSizeScript =
		"""
		() => new Promise((resolve) => {
			const request = indexedDB.open('SqliteStorage', 1);
			request.onerror = () => resolve(-1);
			request.onsuccess = () => {
				const db = request.result;
				if (!db.objectStoreNames.contains('Files')) { resolve(-1); return; }
				const get = db.transaction('Files', 'readonly').objectStore('Files').get('database');
				get.onsuccess = () => resolve(get.result && get.result.data ? get.result.data.length : 0);
				get.onerror = () => resolve(-1);
			};
		})
		""";

	[Fact]
	public async Task AfterTransferSync_LocalCopyIsMirroredToIndexedDb_AndRestoredAfterFullReload()
	{
		Assert.True(await TestRetry.RunAsync(AfterTransferSync_LocalCopyIsMirroredToIndexedDb_AndRestoredAfterFullReload_Runnable), "Test failed after all retry attempts.");
	}

	private async Task AfterTransferSync_LocalCopyIsMirroredToIndexedDb_AndRestoredAfterFullReload_Runnable()
	{
		await SetupAsync();

		// Prove the sync took the whole-database transfer path (the mirror runs before it reports success).
		AssertConsoleContains("Database snapshot transfer completed",
			"the sync should have completed via the whole-database transfer path");

		// 1. The synced database must be mirrored into IndexedDB with real content.
		var recordSize = await Page!.EvaluateAsync<long>(ReadMirroredRecordSizeScript);
		Assert.True(recordSize > 0,
			$"The synced database must be mirrored into IndexedDB ('SqliteStorage'/'Files'/'database'), but the record size is {recordSize}. " +
			"Without this record every page reload starts from an empty local database.");

		// 2. A full page reload wipes MEMFS; the local copy must be restored from IndexedDB at startup.
		await Page.ReloadAsync();
		await Page.WaitForLoadStateAsync(LoadState.Load);
		await HomePage.WaitForPageLoadAsync(ct: CancellationToken);

		AssertConsoleContains("Found existing database in IndexedDB",
			"after a reload the startup restore must find the mirrored database in IndexedDB");
		AssertConsoleContains("Database file exists: true",
			"the restored local database file must exist in the virtual filesystem after startup");

		// 3. The app must run from the restored local copy: the dashboard renders (sync button visible).
		var syncButtonVisible = await HomePage.IsSyncButtonVisibleAsync();
		Assert.True(syncButtonVisible, "the home page must render after the reload so the app runs from the restored local copy");
	}

	private void AssertConsoleContains(string needle, string because)
	{
		Assert.True(TestConsoleLogs.Any(entry => entry.Contains(needle, StringComparison.OrdinalIgnoreCase)),
			$"Expected browser console to contain '{needle}' — {because}. " +
			$"Console entries ({TestConsoleLogs.Count}): {string.Join(" | ", TestConsoleLogs.Take(30))}");
	}
}