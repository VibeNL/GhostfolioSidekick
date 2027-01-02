using Microsoft.Playwright;

namespace PortfolioViewer.WASM.UITests.PageObjects;

/// <summary>Page object for /holding/{symbol} (HoldingDetail).</summary>
public class HoldingDetailPage(IPage page) : BasePageObject(page)
{
	private const string SymbolHeadingSelector = "h1.display-4";
	private const string PositionCardSelector = "h5.card-title:has-text('Current Position')";
	private const string NotFoundSelector = "h5.text-muted:has-text('Holding Not Found')";
	private const string ErrorAlertSelector = ".alert-danger";

	public async Task NavigateToSymbolAsync(string symbol = "AAPL", CancellationToken ct = default)
	{
		await NavigateDirectAsync($"/holding/{Uri.EscapeDataString(symbol)}", ct);
	}

	public async Task NavigateDirectAsync(string? relativePath = null, CancellationToken ct = default)
	{
		await ExecuteWithErrorCheckAsync(async () =>
		{
			var targetUrl = relativePath ?? "/holding/AAPL";
			if (!Uri.IsWellFormedUriString(targetUrl, UriKind.Absolute))
			{
				var baseUri = new Uri(_page.Url);
				targetUrl = new Uri(baseUri, targetUrl).ToString();
			}
			await _page.GotoAsync(targetUrl);
		}, ct);
		await WaitForPageLoadAsync(ct: ct);
	}

	public async Task WaitForPageLoadAsync(int timeout = 30000, CancellationToken ct = default)
	{
		// The symbol heading renders in every state (it comes from the route), so it is the reliable
		// stable state; the other selectors distinguish data / not-found / error.
		await base.WaitForPageLoadAsync([SymbolHeadingSelector, NotFoundSelector, ErrorAlertSelector], timeout, ct);
	}

	public async Task<bool> HasPositionCardAsync()
	{
		try
		{
			var element = await _page.QuerySelectorAsync(PositionCardSelector);
			return element != null && await element.IsVisibleAsync();
		}
		catch { return false; }
	}

	public async Task<bool> IsNotFoundStateAsync()
	{
		try
		{
			var element = await _page.QuerySelectorAsync(NotFoundSelector);
			return element != null && await element.IsVisibleAsync();
		}
		catch { return false; }
	}

	public async Task<bool> IsErrorDisplayedAsync()
	{
		try
		{
			var element = await _page.QuerySelectorAsync(ErrorAlertSelector);
			return element != null && await element.IsVisibleAsync();
		}
		catch { return false; }
	}

	public async Task<bool> HasSymbolHeadingAsync(string symbol)
	{
		try
		{
			var element = await _page.QuerySelectorAsync(SymbolHeadingSelector);
			if (element == null) return false;
			var text = await element.TextContentAsync() ?? string.Empty;
			return text.Contains(symbol, StringComparison.OrdinalIgnoreCase);
		}
		catch { return false; }
	}
}