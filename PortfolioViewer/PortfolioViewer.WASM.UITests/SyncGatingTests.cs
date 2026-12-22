using Microsoft.Playwright;
using GhostfolioSidekick.Tools.TestUtilities;
using PortfolioViewer.WASM.UITests.PageObjects;

namespace PortfolioViewer.WASM.UITests;

/// <summary>
/// Verifies the DataReadinessGuard gating: when the browser profile has no completed sync marker,
/// data pages must never render partial/empty local portfolio data. If the server's data surface is
/// reachable, live server data renders behind a banner; if it is not, the "not synced yet" gate with
/// a Sync now action is shown instead.
/// </summary>
[Collection("WebApplicationFactory")]
public class SyncGatingTests(CustomWebApplicationFactory fixture, BrowserFixture browserFixture) : PlaywrightTestBase(fixture, browserFixture)
{
	[Fact]
	public async Task DataPage_ShouldShowServerBanner_WhenLocalDataMissingAndServerReachable()
	{
		Assert.True(await TestRetry.RunAsync(DataPage_ShouldShowServerBanner_WhenLocalDataMissingAndServerReachable_Runnable), "Test failed after all retry attempts.");
	}

	private async Task DataPage_ShouldShowServerBanner_WhenLocalDataMissingAndServerReachable_Runnable()
	{
		await ClearSyncMarkerAndRestartAppAsync();

		// Client-side navigate to a gated data page (keeps the same WASM runtime).
		await NavigateToRouteAsync("/holdings");

		// Server reachable: live server data renders behind the banner, never the not-synced gate.
		var banner = await Page!.WaitForSelectorAsync(".data-readiness-server-banner", new PageWaitForSelectorOptions { Timeout = 20_000 });
		Assert.NotNull(banner);

		var bannerText = await banner.TextContentAsync() ?? string.Empty;
		Assert.True(bannerText.Contains("Showing server data", StringComparison.OrdinalIgnoreCase),
			$"The server-data banner should explain the source — banner text was: '{bannerText.Trim()}'.");

		// The not-synced gate must not render while the server provides data.
		var gate = await Page.QuerySelectorAsync(".data-readiness-not-synced");
		Assert.Null(gate);

		// The server-data half must actually render: the UITest server DB is seeded, so the holdings
		// page loads real server holdings and shows the portfolio overview — proving real server data
		// (not just the banner) was served. In the test context the default treemap view skips the
		// chart, so the overview header (rendered only once holdings load) is the reliable proof.
		var overview = await Page!.WaitForSelectorAsync("h5:has-text('Portfolio Overview')", new PageWaitForSelectorOptions { Timeout = 20_000 });
		Assert.NotNull(overview);
		Assert.True(await overview.IsVisibleAsync(), "The server-backed portfolio overview should be visible behind the banner.");
	}

	[Fact]
	public async Task DataPage_ShouldShowNotSyncedGate_WhenLocalDataMissingAndServerUnreachable()
	{
		Assert.True(await TestRetry.RunAsync(DataPage_ShouldShowNotSyncedGate_WhenLocalDataMissingAndServerUnreachable_Runnable), "Test failed after all retry attempts.");
	}

	private async Task DataPage_ShouldShowNotSyncedGate_WhenLocalDataMissingAndServerUnreachable_Runnable()
	{
		await ClearSyncMarkerAndRestartAppAsync();

		// Make the server's data surface unreachable: the health probe fails, so the gate is shown.
		// Offline mode (not request interception) so the app's service worker cannot bypass the block.
		await Page!.Context.SetOfflineAsync(true);

		// Client-side navigate to a gated data page (keeps the same WASM runtime).
		await NavigateToRouteAsync("/holdings");

		// The gate replaces the page content: explanation + visible Sync now button, no data table.
		var gate = await Page!.WaitForSelectorAsync(".data-readiness-not-synced", new PageWaitForSelectorOptions { Timeout = 20_000 });
		Assert.NotNull(gate);

		var gateText = await gate.TextContentAsync() ?? string.Empty;
		Assert.True(gateText.Contains("Data not synced yet", StringComparison.OrdinalIgnoreCase),
			$"The not-synced gate should explain the missing data — gate text was: '{gateText.Trim()}'.");

		var syncNowButton = await Page.QuerySelectorAsync(".data-readiness-not-synced button.btn-primary");
		Assert.NotNull(syncNowButton);
		Assert.True(await syncNowButton.IsVisibleAsync(), "The 'Sync now' button should be visible in the not-synced gate.");

		var tables = await Page.QuerySelectorAllAsync("table");
		// No data table should be rendered while local data is not synced.
		Assert.Empty(tables);
	}

	private async Task ClearSyncMarkerAndRestartAppAsync()
	{
		// Log in first so the auth token stays in localStorage while we remove only the sync marker.
		await LoginPage.LoginAsync(ServerAddress, CustomWebApplicationFactory.TestAccessToken, CancellationToken);
		await LoginPage.WaitForSuccessfulLoginAsync();

		// Remove only the sync marker (keep the auth token) and restart the WASM app so
		// SyncStateService.InitializeAsync boots with LocalDataReady=false.
		await Page!.EvaluateAsync("localStorage.removeItem('lastSyncTime')");
		await Page.GotoAsync(ServerAddress);
		await Page.WaitForLoadStateAsync(LoadState.NetworkIdle);

		// Home hosts the sync UI (not gated) and shows the not-synced banner.
		var banner = await Page.WaitForSelectorAsync(".sync-banner", new PageWaitForSelectorOptions { Timeout = 20_000 });
		Assert.NotNull(banner);
	}

	/// <summary>
	/// Client-side navigation: Blazor's router intercepts internal anchor clicks, so the app re-renders the route
	/// instead of restarting the whole WASM runtime.
	/// </summary>
	private async Task NavigateToRouteAsync(string route)
	{
		await Page!.EvaluateAsync("route => { const anchor = document.createElement('a'); anchor.href = route; document.body.appendChild(anchor); anchor.click(); anchor.remove(); }", route);

		try
		{
			await Page!.WaitForFunctionAsync("route => window.location.pathname === route", route, new PageWaitForFunctionOptions { Timeout = 15_000 });
		}
		catch (TimeoutException ex)
		{
			throw new InvalidOperationException($"{route}: pathname did not change within 15s — router may not have intercepted the anchor click (app not booted?)", ex);
		}
	}
}