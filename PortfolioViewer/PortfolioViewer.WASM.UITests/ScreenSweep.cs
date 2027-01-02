using Microsoft.Playwright;
using PortfolioViewer.WASM.UITests.PageObjects;

namespace PortfolioViewer.WASM.UITests;

/// <summary>
/// Post-sync screen sweep: visits every top-level screen and asserts a stable render (tri-state via
/// <see cref="PageRenderAssertions.AssertRendered"/>, plus seeded <see cref="TestDataSeeder"/> symbols
/// when rows are present). Shared by the transfer-path sweep and the row-sync (partial) sweep so both
/// sync paths are proven against the exact same screen contract.
/// </summary>
public static class ScreenSweep
{
	private static readonly string[] SeededSymbols = ["AAPL", "GOOGL", "BTC", "VTI", "US10Y"];

	public static async Task SweepAllScreensAsync(IPage page, string scenario, CancellationToken ct = default)
	{
		await SweepHomeAsync(page, scenario, ct);
		await SweepHoldingsAsync(page, scenario, ct);
		await SweepHoldingDetailAsync(page, scenario, ct);
		var accountId = await SweepAccountsAsync(page, scenario, ct);
		await SweepAccountDetailAsync(page, scenario, accountId, ct);
		await SweepAccountYearSummaryAsync(page, scenario, accountId, ct);
		await SweepDividendsAsync(page, scenario, ct);
		await SweepTransactionsAsync(page, scenario, ct);
		await SweepTransactionDebugAsync(page, scenario, ct);
		await SweepTaxReportAsync(page, scenario, ct);
		await SweepTopMoversAsync(page, scenario, ct);
		await SweepPriceTargetsAsync(page, scenario, ct);
		await SweepHoldingsPriceTargetsAsync(page, scenario, ct);
		await SweepPortfolioTimeSeriesAsync(page, scenario, ct);
		await SweepDataIssuesAsync(page, scenario, ct);
		await SweepTablesAsync(page, scenario, ct);
		await SweepHoldingIdentifierMappingsAsync(page, scenario, ct);
		await SweepTaskStatusAsync(page, scenario, ct);
	}

	private static async Task SweepHomeAsync(IPage page, string scenario, CancellationToken ct)
	{
		await RouteNavigator.NavigateToRouteAsync(page, "/", ct);
		var homePage = new HomePage(page);
		await homePage.WaitForPageLoadAsync(ct: ct);

		var syncVisible = await homePage.IsSyncButtonVisibleAsync();
		Assert.True(syncVisible, $"{scenario}: Home should render the sync button after sync.");

		var hasLastSync = await homePage.HasLastSyncTimeAsync();
		Assert.True(hasLastSync, $"{scenario}: Home should show the last-sync time after a completed sync.");
	}

	private static async Task SweepHoldingsAsync(IPage page, string scenario, CancellationToken ct)
	{
		await RouteNavigator.NavigateToRouteAsync(page, "/holdings", ct);
		var holdingsPage = new HoldingsPage(page);
		await holdingsPage.WaitForPageLoadAsync(ct: ct);
		await holdingsPage.SwitchToTableModeAsync();

		var hasRows = await holdingsPage.HasHoldingsDataRowsAsync();
		var isEmpty = await holdingsPage.IsEmptyStateDisplayedAsync();
		var hasError = await holdingsPage.IsErrorDisplayedAsync();
		PageRenderAssertions.AssertRendered($"{scenario} Holdings", hasRows, isEmpty, hasError);

		await PageRenderAssertions.AssertSeededSymbolsWhenRowsPresentAsync($"{scenario} Holdings", hasRows, SeededSymbols, holdingsPage.HasHoldingSymbolAsync);
	}

	private static async Task SweepHoldingDetailAsync(IPage page, string scenario, CancellationToken ct)
	{
		await RouteNavigator.NavigateToRouteAsync(page, "/holding/AAPL", ct);
		var detailPage = new HoldingDetailPage(page);
		await detailPage.WaitForPageLoadAsync(ct: ct);

		var hasData = await detailPage.HasPositionCardAsync();
		var isNotFound = await detailPage.IsNotFoundStateAsync();
		var hasError = await detailPage.IsErrorDisplayedAsync();
		PageRenderAssertions.AssertRendered($"{scenario} HoldingDetail", hasData, isNotFound, hasError);

		Assert.True(await detailPage.HasSymbolHeadingAsync("AAPL"),
			$"{scenario} HoldingDetail: the heading should show the requested symbol AAPL.");
	}

	private static async Task<string?> SweepAccountsAsync(IPage page, string scenario, CancellationToken ct)
	{
		await RouteNavigator.NavigateToRouteAsync(page, "/accounts", ct);
		var accountsPage = new AccountsPage(page);
		await accountsPage.WaitForPageLoadAsync(ct: ct);

		var hasRows = await accountsPage.HasAccountDataRowsAsync();
		var isEmpty = await accountsPage.IsEmptyStateDisplayedAsync();
		var hasError = await accountsPage.IsErrorDisplayedAsync();
		PageRenderAssertions.AssertRendered($"{scenario} Accounts", hasRows, isEmpty, hasError);

		if (hasRows)
		{
			Assert.True(await accountsPage.HasAccountNameAsync("Test Account"),
				$"{scenario} Accounts: the seeded 'Test Account' row should be rendered when account rows are present.");
		}

		return await accountsPage.GetFirstAccountDetailHrefAsync();
	}

	private static async Task SweepAccountDetailAsync(IPage page, string scenario, string? accountHref, CancellationToken ct)
	{
		if (accountHref is null)
		{
			Console.WriteLine($"[Sweep] {scenario}: no account detail link rendered — skipping AccountDetail and AccountYearSummary screens.");
			return;
		}

		var accountId = accountHref.Split('/', 3)[2];
		await RouteNavigator.NavigateToRouteAsync(page, $"/accounts/{accountId}", ct);
		var detailPage = new AccountDetailPage(page);
		await detailPage.WaitForPageLoadAsync(ct: ct);

		var hasData = await detailPage.HasAccountOverviewAsync();
		var isNotFound = await detailPage.IsNotFoundStateAsync();
		var hasError = await detailPage.IsErrorDisplayedAsync();
		PageRenderAssertions.AssertRendered($"{scenario} AccountDetail", hasData, isNotFound, hasError);

		if (hasData)
		{
			Assert.True(await detailPage.HasAccountNameAsync("Test Account"),
				$"{scenario} AccountDetail: the account overview should show the seeded 'Test Account' name.");
		}
	}

	private static async Task SweepAccountYearSummaryAsync(IPage page, string scenario, string? accountHref, CancellationToken ct)
	{
		if (accountHref is null)
		{
			return;
		}

		var accountId = accountHref.Split('/', 3)[2];
		var year = DateTime.UtcNow.Year;
		await RouteNavigator.NavigateToRouteAsync(page, $"/tax-report/account/{accountId}/{year}", ct);
		var summaryPage = new AccountYearSummaryPage(page);
		await summaryPage.WaitForPageLoadAsync(ct: ct);

		Assert.True(await summaryPage.HasPageHeadingAsync(),
			$"{scenario} AccountYearSummary: the 'Account Year Summary' heading should render.");

		var hasRows = await summaryPage.HasSummaryRowsAsync();
		var hasError = await summaryPage.IsErrorDisplayedAsync();
		PageRenderAssertions.AssertRendered($"{scenario} AccountYearSummary", hasRows, hasError);
	}

	private static async Task SweepDividendsAsync(IPage page, string scenario, CancellationToken ct)
	{
		await RouteNavigator.NavigateToRouteAsync(page, "/dividends", ct);
		var dividendsPage = new UpcomingDividendsPage(page);
		await dividendsPage.WaitForPageLoadAsync(ct: ct);

		var hasRows = await dividendsPage.HasDividendRowsAsync();
		var isEmpty = await dividendsPage.IsEmptyStateDisplayedAsync();
		var hasError = await dividendsPage.IsErrorDisplayedAsync();
		PageRenderAssertions.AssertRendered($"{scenario} Dividends", hasRows, isEmpty, hasError);

		await PageRenderAssertions.AssertSeededSymbolsWhenRowsPresentAsync($"{scenario} Dividends", hasRows, ["AAPL"], dividendsPage.HasDividendSymbolAsync);
	}

	private static async Task SweepTransactionsAsync(IPage page, string scenario, CancellationToken ct)
	{
		await RouteNavigator.NavigateToRouteAsync(page, "/transactions", ct);
		var transactionsPage = new TransactionsPage(page);
		await transactionsPage.WaitForPageLoadAsync(ct: ct);

		var hasRows = await transactionsPage.HasTransactionsAsync();
		var isEmpty = await transactionsPage.IsEmptyStateDisplayedAsync();
		var hasError = await transactionsPage.IsErrorDisplayedAsync();
		PageRenderAssertions.AssertRendered($"{scenario} Transactions", hasRows, isEmpty, hasError);

		if (hasRows)
		{
			var rows = await transactionsPage.GetTransactionRowsAsync(50);
			Assert.True(rows.Any(r => r.Symbol.Contains("AAPL", StringComparison.OrdinalIgnoreCase)),
				$"{scenario} Transactions: the seeded AAPL transactions should be listed when rows are present (first symbols: {string.Join(", ", rows.Take(5).Select(r => r.Symbol))}).");
		}
	}

	private static async Task SweepTransactionDebugAsync(IPage page, string scenario, CancellationToken ct)
	{
		await RouteNavigator.NavigateToRouteAsync(page, "/transaction-debug", ct);
		var debugPage = new TransactionDebugPage(page);
		await debugPage.WaitForPageLoadAsync(ct: ct);

		Assert.True(await debugPage.HasPageHeadingAsync(),
			$"{scenario} TransactionDebug: the 'Transaction Debug View' heading should render.");

		var hasRows = await debugPage.HasDebugRowsAsync();
		var isEmpty = await debugPage.HasNoDataMessageAsync();
		var hasError = await debugPage.IsErrorDisplayedAsync();
		PageRenderAssertions.AssertRendered($"{scenario} TransactionDebug", hasRows, isEmpty, hasError);
	}

	private static async Task SweepTaxReportAsync(IPage page, string scenario, CancellationToken ct)
	{
		await RouteNavigator.NavigateToRouteAsync(page, "/tax-report", ct);
		var taxReportPage = new TaxReportPage(page);
		await taxReportPage.WaitForPageLoadAsync(ct: ct);

		var hasRows = await taxReportPage.HasReportRowsAsync();
		var isEmpty = await taxReportPage.IsEmptyStateDisplayedAsync();
		var hasError = await taxReportPage.IsErrorDisplayedAsync();
		PageRenderAssertions.AssertRendered($"{scenario} TaxReport", hasRows, isEmpty, hasError);
	}

	private static async Task SweepTopMoversAsync(IPage page, string scenario, CancellationToken ct)
	{
		await RouteNavigator.NavigateToRouteAsync(page, "/top-movers", ct);
		var topMoversPage = new TopMoversPage(page);
		await topMoversPage.WaitForPageLoadAsync(ct: ct);

		var hasRisers = await topMoversPage.HasRiserEntriesAsync();
		var hasLosers = await topMoversPage.HasLoserEntriesAsync();
		var hasNoRisers = await topMoversPage.HasNoRisersMessageAsync();
		var hasNoLosers = await topMoversPage.HasNoLosersMessageAsync();
		var hasError = await topMoversPage.IsErrorDisplayedAsync();

		PageRenderAssertions.AssertRendered(
			$"{scenario} TopMovers",
			hasRisers || hasLosers,
			hasNoRisers || hasNoLosers,
			hasError);
	}

	private static async Task SweepPriceTargetsAsync(IPage page, string scenario, CancellationToken ct)
	{
		await RouteNavigator.NavigateToRouteAsync(page, "/price-targets", ct);
		var priceTargetsPage = new PriceTargetsPage(page);
		await priceTargetsPage.WaitForPageLoadAsync(ct: ct);

		var hasRows = await priceTargetsPage.HasPriceTargetDataRowsAsync();
		var isEmpty = await priceTargetsPage.IsEmptyStateDisplayedAsync();
		var hasError = await priceTargetsPage.IsErrorDisplayedAsync();
		PageRenderAssertions.AssertRendered($"{scenario} PriceTargets", hasRows, isEmpty, hasError);

		await PageRenderAssertions.AssertSeededSymbolsWhenRowsPresentAsync($"{scenario} PriceTargets", hasRows, ["AAPL", "GOOGL", "BTC", "VTI"], priceTargetsPage.HasPriceTargetSymbolAsync);
	}

	private static async Task SweepHoldingsPriceTargetsAsync(IPage page, string scenario, CancellationToken ct)
	{
		await RouteNavigator.NavigateToRouteAsync(page, "/holdings-price-targets", ct);
		var page2 = new HoldingsPriceTargetsPage(page);
		await page2.WaitForPageLoadAsync(ct: ct);

		var hasRows = await page2.HasDataRowsAsync();
		var isEmpty = await page2.IsEmptyStateDisplayedAsync();
		var hasError = await page2.IsErrorDisplayedAsync();
		PageRenderAssertions.AssertRendered($"{scenario} HoldingsPriceTargets", hasRows, isEmpty, hasError);

		// This page only lists holdings that HAVE analyst price targets (PriceTargetsService filters on
		// db.PriceTargets), and TestDataSeeder seeds price targets for exactly these four symbols — US10Y
		// (a bond) deliberately has none, so it must not be expected here.
		await PageRenderAssertions.AssertSeededSymbolsWhenRowsPresentAsync($"{scenario} HoldingsPriceTargets", hasRows, ["AAPL", "GOOGL", "BTC", "VTI"], page2.HasSymbolAsync);
	}

	private static async Task SweepPortfolioTimeSeriesAsync(IPage page, string scenario, CancellationToken ct)
	{
		await RouteNavigator.NavigateToRouteAsync(page, "/portfolio-timeseries", ct);
		var timeSeriesPage = new PortfolioTimeSeriesPage(page);
		await timeSeriesPage.WaitForPageLoadAsync(ct: ct);
		await timeSeriesPage.SwitchToTableModeAsync();

		var hasRows = await timeSeriesPage.HasTimeSeriesRowsAsync();
		var isEmpty = await timeSeriesPage.IsEmptyStateDisplayedAsync();
		var hasError = await timeSeriesPage.IsErrorDisplayedAsync();
		PageRenderAssertions.AssertRendered($"{scenario} PortfolioTimeSeries", hasRows, isEmpty, hasError);
	}

	private static async Task SweepDataIssuesAsync(IPage page, string scenario, CancellationToken ct)
	{
		await RouteNavigator.NavigateToRouteAsync(page, "/data-issues", ct);
		var dataIssuesPage = new DataIssuesPage(page);
		await dataIssuesPage.WaitForPageLoadAsync(ct: ct);

		var hasIssues = await dataIssuesPage.HasIssuesListAsync();
		var noIssues = await dataIssuesPage.HasNoIssuesMessageAsync();
		var hasError = await dataIssuesPage.IsErrorDisplayedAsync();
		PageRenderAssertions.AssertRendered($"{scenario} DataIssues", hasIssues, noIssues, hasError);
	}

	private static async Task SweepTablesAsync(IPage page, string scenario, CancellationToken ct)
	{
		await RouteNavigator.NavigateToRouteAsync(page, "/tables", ct);
		var tablesPage = new TablesPage(page);
		await tablesPage.WaitForPageLoadAsync(ct: ct);

		var hasTitle = await tablesPage.HasTableViewerTitleAsync();
		Assert.True(hasTitle, $"{scenario} Tables: the 'Table Viewer' title should render.");

		var hasTableSelector = await tablesPage.HasTableSelectorAsync();
		Assert.True(hasTableSelector, $"{scenario} Tables: the table selector dropdown should render.");
	}

	private static async Task SweepHoldingIdentifierMappingsAsync(IPage page, string scenario, CancellationToken ct)
	{
		await RouteNavigator.NavigateToRouteAsync(page, "/holding-identifier-mappings", ct);
		var mappingsPage = new HoldingIdentifierMappingsPage(page);
		await mappingsPage.WaitForPageLoadAsync(ct: ct);

		var hasRows = await mappingsPage.HasMappingRowsAsync();
		var isEmpty = await mappingsPage.IsEmptyStateDisplayedAsync();
		var hasError = await mappingsPage.IsErrorDisplayedAsync();
		PageRenderAssertions.AssertRendered($"{scenario} HoldingIdentifierMappings", hasRows, isEmpty, hasError);

		await PageRenderAssertions.AssertSeededSymbolsWhenRowsPresentAsync($"{scenario} HoldingIdentifierMappings", hasRows, ["AAPL"], mappingsPage.HasSymbolAsync);
	}

	private static async Task SweepTaskStatusAsync(IPage page, string scenario, CancellationToken ct)
	{
		await RouteNavigator.NavigateToRouteAsync(page, "/task-status", ct);
		var taskStatusPage = new TaskStatusPage(page);
		await taskStatusPage.WaitForPageLoadAsync(ct: ct);

		Assert.True(await taskStatusPage.HasTaskStatusTitleAsync(),
			$"{scenario} TaskStatus: the 'Task Status' title should render.");

		var hasRows = await taskStatusPage.HasTaskRowsAsync();
		var isEmpty = await taskStatusPage.HasNoTaskDataMessageAsync();
		var hasError = await taskStatusPage.IsErrorDisplayedAsync();
		PageRenderAssertions.AssertRendered($"{scenario} TaskStatus", hasRows, isEmpty, hasError);
	}
}