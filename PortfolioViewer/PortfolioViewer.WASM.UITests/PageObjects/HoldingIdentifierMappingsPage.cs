using Microsoft.Playwright;

namespace PortfolioViewer.WASM.UITests.PageObjects;

/// <summary>Page object for /holding-identifier-mappings (HoldingIdentifierMappings).</summary>
public class HoldingIdentifierMappingsPage(IPage page) : BasePageObject(page)
{
	private const string PageHeadingSelector = "h1.display-5:has-text('Identifier Mappings')";
	private const string EmptyStateSelector = "h5.text-muted:has-text('No Identifier Mappings Found')";
	private const string ErrorAlertSelector = ".alert-danger";
	private const string TableRowSelector = "table.table tbody tr";

	public async Task NavigateDirectAsync(string? relativePath = null, CancellationToken ct = default)
	{
		await ExecuteWithErrorCheckAsync(async () =>
		{
			var targetUrl = relativePath ?? "/holding-identifier-mappings";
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
		await base.WaitForPageLoadAsync([PageHeadingSelector, EmptyStateSelector, ErrorAlertSelector], timeout, ct);
	}

	public async Task<bool> HasPageHeadingAsync()
	{
		try
		{
			var element = await _page.QuerySelectorAsync(PageHeadingSelector);
			return element != null && await element.IsVisibleAsync();
		}
		catch { return false; }
	}

	public async Task<bool> IsEmptyStateDisplayedAsync()
	{
		try
		{
			var element = await _page.QuerySelectorAsync(EmptyStateSelector);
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

	public async Task<bool> HasMappingRowsAsync(int minimumRows = 1)
	{
		try
		{
			var rows = await _page.QuerySelectorAllAsync(TableRowSelector);
			return rows.Count >= minimumRows;
		}
		catch { return false; }
	}

	public async Task<bool> HasSymbolAsync(string symbol)
	{
		try
		{
			var rows = await _page.QuerySelectorAllAsync(TableRowSelector);
			foreach (var row in rows)
			{
				var text = await row.TextContentAsync() ?? string.Empty;
				if (text.Contains(symbol, StringComparison.OrdinalIgnoreCase))
					return true;
			}
			return false;
		}
		catch { return false; }
	}
}