using Microsoft.Playwright;
using GhostfolioSidekick.Tools.TestUtilities;
using PortfolioViewer.WASM.UITests.PageObjects;

namespace PortfolioViewer.WASM.UITests;

/// <summary>
/// Verifies the DataReadinessGuard gating: when the browser profile has no completed sync marker,
/// data pages must never render partial/empty portfolio data — they show the "not synced yet" gate
/// with a Sync now action instead.
/// </summary>
[Collection("WebApplicationFactory")]
public class SyncGatingTests(CustomWebApplicationFactory fixture, BrowserFixture browserFixture) : PlaywrightTestBase(fixture, browserFixture)
{
	[Fact]
	public async Task DataPage_ShouldShowNotSyncedGate_WhenLocalDataMissing()
	{
		Assert.True(await TestRetry.RunAsync(DataPage_ShouldShowNotSyncedGate_WhenLocalDataMissing_Runnable), "Test failed after all retry attempts.");
	}

	private async Task DataPage_ShouldShowNotSyncedGate_WhenLocalDataMissing_Runnable()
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

		// Client-side navigate to a gated data page (keeps the same WASM runtime).
		await NavigateToRouteAsync("/holdings");

		// The gate replaces the page content: explanation + visible Sync now button, no data table.
		var gate = await Page.WaitForSelectorAsync(".data-readiness-not-synced", new PageWaitForSelectorOptions { Timeout = 20_000 });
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