using Microsoft.Playwright;
using GhostfolioSidekick.Tools.TestUtilities;
using PortfolioViewer.WASM.UITests.PageObjects;

namespace PortfolioViewer.WASM.UITests;

/// <summary>
/// Verifies the DataReadinessGuard gating: when the browser profile has no completed sync marker,
/// data pages must never render partial/empty local portfolio data. If the server's data surface is
/// reachable, live server data renders silently (no data-source banner); if it is not, the
/// "not synced yet" gate with a Sync now action is shown instead.
/// </summary>
[Collection("WebApplicationFactory")]
public class SyncGatingTests(CustomWebApplicationFactory fixture, BrowserFixture browserFixture) : PlaywrightTestBase(fixture, browserFixture)
{
	[Fact]
	public async Task DataPage_ShouldShowServerData_Silently_WhenLocalDataMissingAndServerReachable()
	{
		Assert.True(await TestRetry.RunAsync(DataPage_ShouldShowServerData_Silently_WhenLocalDataMissingAndServerReachable_Runnable), "Test failed after all retry attempts.");
	}

	private async Task DataPage_ShouldShowServerData_Silently_WhenLocalDataMissingAndServerReachable_Runnable()
	{
		await ClearSyncMarkerAndRestartAppAsync();

		// Client-side navigate to a gated data page (keeps the same WASM runtime).
		await NavigateToRouteAsync("/holdings");

		// The server-data half must actually render silently: the UITest server DB is seeded, so the
		// holdings page loads real server holdings and shows the portfolio overview — proving real
		// server data was served. In the test context the default treemap view skips the chart, so the
		// overview header (rendered only once holdings load) is the reliable proof.
		//
		// Wait for this positive signal FIRST: the guard resolves its server probe asynchronously after
		// the route changes, so absence checks taken immediately after navigation race the first render
		// and can observe a transient state under load. Once the overview is visible the guard has
		// settled on server data, so a persistent gate would be impossible — yet a stable gate or
		// banner still present in the DOM now fails the checks below.
		var overview = await Page!.WaitForSelectorAsync("h5:has-text('Portfolio Overview')", new PageWaitForSelectorOptions { Timeout = 20_000 });
		Assert.NotNull(overview);
		Assert.True(await overview.IsVisibleAsync(), "The server-backed portfolio overview should be visible without any banner.");

		// The server-data banner was removed: no screen may display the "Showing server data" message.
		var banner = await Page!.QuerySelectorAsync(".data-readiness-server-banner");
		Assert.Null(banner);

		// The not-synced gate must not render while the server provides data.
		var gate = await Page.QuerySelectorAsync(".data-readiness-not-synced");
		Assert.Null(gate);
	}

	[Fact]
	public async Task DataPage_ShouldShowNotSyncedGate_WhenLocalDataMissingAndServerUnreachable()
	{
		Assert.True(await TestRetry.RunAsync(DataPage_ShouldShowNotSyncedGate_WhenLocalDataMissingAndServerUnreachable_Runnable), "Test failed after all retry attempts.");
	}

	private async Task DataPage_ShouldShowNotSyncedGate_WhenLocalDataMissingAndServerUnreachable_Runnable()
	{
		// Reset any offline state from a previous TestRetry attempt — the context is shared across
		// attempts, and an attempt that left the context offline would block login/navigation here.
		await Page!.Context.SetOfflineAsync(false);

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