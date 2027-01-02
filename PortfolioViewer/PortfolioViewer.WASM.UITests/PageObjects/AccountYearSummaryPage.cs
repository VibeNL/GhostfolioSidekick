using Microsoft.Playwright;

namespace PortfolioViewer.WASM.UITests.PageObjects;

/// <summary>Page object for /tax-report/account/{AccountId}/{Year} (AccountYearSummary).</summary>
public class AccountYearSummaryPage(IPage page) : BasePageObject(page)
{
	private const string PageHeadingSelector = "h2:has-text('Account Year Summary')";
	private const string AssetChangesSelector = "h4:has-text('Asset Changes')";
	private const string ErrorSelector = "div.col-12.text-danger";
	private const string TableRowSelector = "table.table tbody tr";

	public async Task NavigateToAccountYearAsync(int accountId, int year, CancellationToken ct = default)
	{
		await NavigateDirectAsync($"/tax-report/account/{accountId}/{year}", ct);
	}

	public async Task NavigateDirectAsync(string? relativePath = null, CancellationToken ct = default)
	{
		await ExecuteWithErrorCheckAsync(async () =>
		{
			var targetUrl = relativePath ?? "/tax-report";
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
		// The heading renders unconditionally (outside the loading/error conditionals), so it is the
		// stable state; the error selector distinguishes the failure state.
		await base.WaitForPageLoadAsync([PageHeadingSelector, AssetChangesSelector, ErrorSelector], timeout, ct);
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

	public async Task<bool> HasSummaryRowsAsync(int minimumRows = 1)
	{
		try
		{
			var rows = await _page.QuerySelectorAllAsync(TableRowSelector);
			return rows.Count >= minimumRows;
		}
		catch { return false; }
	}

	public async Task<bool> IsErrorDisplayedAsync()
	{
		try
		{
			var element = await _page.QuerySelectorAsync(ErrorSelector);
			return element != null && await element.IsVisibleAsync();
		}
		catch { return false; }
	}
}