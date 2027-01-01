using Microsoft.Playwright;

namespace PortfolioViewer.WASM.UITests;

/// <summary>
/// Client-side route navigation for multi-route flows: Blazor's router intercepts internal anchor
/// clicks, so the app re-renders the route instead of restarting the whole WASM runtime. A hard
/// GotoAsync per route would reboot the app (~10s boot each) — use this for sweeps that visit many
/// screens after the initial boot.
/// </summary>
public static class RouteNavigator
{
	public static async Task NavigateToRouteAsync(IPage page, string route, CancellationToken ct = default)
	{
		await page.EvaluateAsync(
			"route => { const anchor = document.createElement('a'); anchor.href = route; document.body.appendChild(anchor); anchor.click(); anchor.remove(); }",
			route);

		try
		{
			await page.WaitForFunctionAsync(
				"route => window.location.pathname === route",
				route,
				new PageWaitForFunctionOptions { Timeout = 15_000 })
				.WaitAsync(ct);
		}
		catch (TimeoutException ex)
		{
			throw new InvalidOperationException(
				$"{route}: pathname did not change within 15s — router may not have intercepted the anchor click (app not booted?)",
				ex);
		}
	}
}