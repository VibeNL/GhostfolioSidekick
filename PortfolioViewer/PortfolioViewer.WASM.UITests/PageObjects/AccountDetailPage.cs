using Microsoft.Playwright;

namespace PortfolioViewer.WASM.UITests.PageObjects;

/// <summary>Page object for /accounts/{accountId} (AccountDetail).</summary>
public class AccountDetailPage(IPage page) : BasePageObject(page)
{
	private const string AccountCardSelector = "h4.card-title:has-text('Account')";
	private const string ValueHistorySelector = "h5.card-title:has-text('Account Value History')";
	private const string NotFoundSelector = "h5.text-muted:has-text('Account Not Found')";
	private const string ErrorAlertSelector = ".alert-danger";

	public async Task NavigateToAccountAsync(string accountId, CancellationToken ct = default)
	{
		await NavigateDirectAsync($"/accounts/{accountId}", ct);
	}

	public async Task NavigateDirectAsync(string? relativePath = null, CancellationToken ct = default)
	{
		await ExecuteWithErrorCheckAsync(async () =>
		{
			var targetUrl = relativePath ?? "/accounts";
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
		await base.WaitForPageLoadAsync([AccountCardSelector, ValueHistorySelector, NotFoundSelector, ErrorAlertSelector], timeout, ct);
	}

	public async Task<bool> HasAccountOverviewAsync()
	{
		try
		{
			var element = await _page.QuerySelectorAsync(AccountCardSelector);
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

	public async Task<bool> HasAccountNameAsync(string accountName)
	{
		try
		{
			var element = await _page.QuerySelectorAsync(AccountCardSelector);
			if (element == null) return false;
			var text = await element.TextContentAsync() ?? string.Empty;
			return text.Contains(accountName, StringComparison.OrdinalIgnoreCase);
		}
		catch { return false; }
	}
}