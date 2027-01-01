using Microsoft.Playwright;

namespace PortfolioViewer.WASM.UITests.PageObjects;

/// <summary>Page object for /transaction-debug (TransactionDebug).</summary>
public class TransactionDebugPage(IPage page) : BasePageObject(page)
{
	private const string PageHeadingSelector = "h2:has-text('Transaction Debug View')";
	private const string NoDataSelector = ".alert-info:has-text('No transaction debug data available')";
	private const string ErrorAlertSelector = ".alert-danger";
	private const string TableRowSelector = "table.table tbody tr";
	private const string AccountSelectSelector = "#accountSelect";

	public async Task NavigateDirectAsync(string? relativePath = null, CancellationToken ct = default)
	{
		await ExecuteWithErrorCheckAsync(async () =>
		{
			var targetUrl = relativePath ?? "/transaction-debug";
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
		await base.WaitForPageLoadAsync([PageHeadingSelector, NoDataSelector, ErrorAlertSelector], timeout, ct);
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

	public async Task<bool> HasAccountSelectorAsync()
	{
		try
		{
			var element = await _page.QuerySelectorAsync(AccountSelectSelector);
			return element != null;
		}
		catch { return false; }
	}

	public async Task<bool> HasNoDataMessageAsync()
	{
		try
		{
			var element = await _page.QuerySelectorAsync(NoDataSelector);
			return element != null && await element.IsVisibleAsync();
		}
		catch { return false; }
	}

	public async Task<bool> HasDebugRowsAsync(int minimumRows = 1)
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
			var element = await _page.QuerySelectorAsync(ErrorAlertSelector);
			return element != null && await element.IsVisibleAsync();
		}
		catch { return false; }
	}
}