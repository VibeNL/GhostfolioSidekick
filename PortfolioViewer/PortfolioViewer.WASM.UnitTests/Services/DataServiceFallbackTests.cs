using AwesomeAssertions;
using GhostfolioSidekick.Model.Accounts;
using GhostfolioSidekick.PortfolioViewer.WASM.Data.Models;
using GhostfolioSidekick.PortfolioViewer.WASM.Data.Services;
using GhostfolioSidekick.PortfolioViewer.WASM.Services;
using GhostfolioSidekick.PortfolioViewer.WASM.Services.ServerData;
using Moq;

namespace GhostfolioSidekick.PortfolioViewer.WASM.UnitTests.Services
{
	/// <summary>
	/// Tests for the scope-aware fallback decorators: every method must delegate to the single source
	/// chosen by the sticky selector — the no-mixing guarantee. One selector (one scope) drives every
	/// decorator consistently, so a render can never combine local and server rows.
	/// </summary>
	public class DataServiceFallbackTests
	{
		private static SyncStateService CreateSyncState(bool localDataReady)
		{
			var tracking = new Mock<ISyncTrackingService>();
			tracking.Setup(t => t.GetLastSyncTimeAsync()).ReturnsAsync(localDataReady ? new DateTime(2026, 1, 1) : (DateTime?)null);

			var probe = new Mock<ILocalDataReadinessProbe>();
			probe.Setup(p => p.HasSyncedDataAsync(It.IsAny<CancellationToken>())).ReturnsAsync(true);

			var syncState = new SyncStateService(tracking.Object, probe.Object);
			syncState.InitializeAsync().GetAwaiter().GetResult();
			return syncState;
		}

		[Fact]
		public async Task LocalNotReady_AllAccountMethods_ShouldUseServer_AndNeverTouchLocal()
		{
			var selector = new DataScopeSelector(CreateSyncState(localDataReady: false));
			var local = new Mock<IAccountDataService>();
			var server = new Mock<IAccountDataService>();

			var accounts = new List<Account> { new("Server broker") };
			var history = new List<AccountValueHistoryPoint>();
			var symbols = new List<string> { "MSFT" };
			var taxRows = new List<TaxReportRow>();
			var minDate = new DateOnly(2020, 1, 1);

			server.Setup(s => s.GetAccountInfo()).ReturnsAsync(accounts);
			server.Setup(s => s.GetAccountByIdAsync(7)).ReturnsAsync(accounts[0]);
			server.Setup(s => s.GetAccountValueHistoryAsync(It.IsAny<DateOnly>(), It.IsAny<DateOnly>(), It.IsAny<CancellationToken>())).ReturnsAsync(history);
			server.Setup(s => s.GetMinDateAsync(It.IsAny<CancellationToken>())).ReturnsAsync(minDate);
			server.Setup(s => s.GetAccountsAsync(It.IsAny<string?>(), It.IsAny<CancellationToken>())).ReturnsAsync(accounts);
			server.Setup(s => s.GetSymbolProfilesAsync(It.IsAny<int?>(), It.IsAny<CancellationToken>())).ReturnsAsync(symbols);
			server.Setup(s => s.GetTaxReportAsync(It.IsAny<CancellationToken>())).ReturnsAsync(taxRows);

			var cut = new AccountDataServiceFallback(selector, local.Object, server.Object);

			(await cut.GetAccountInfo()).Should().BeSameAs(accounts);
			(await cut.GetAccountByIdAsync(7)).Should().BeSameAs(accounts[0]);
			(await cut.GetAccountValueHistoryAsync(minDate, minDate, TestContext.Current.CancellationToken)).Should().BeSameAs(history);
			(await cut.GetMinDateAsync(TestContext.Current.CancellationToken)).Should().Be(minDate);
			(await cut.GetAccountsAsync("MSFT", TestContext.Current.CancellationToken)).Should().BeSameAs(accounts);
			(await cut.GetSymbolProfilesAsync(null, TestContext.Current.CancellationToken)).Should().BeSameAs(symbols);
			(await cut.GetTaxReportAsync(TestContext.Current.CancellationToken)).Should().BeSameAs(taxRows);

			local.Invocations.Should().BeEmpty("no local call may happen while the scope decided Server");
			server.Verify(s => s.GetAccountInfo(), Times.Once);
			server.Verify(s => s.GetAccountByIdAsync(7), Times.Once);
			server.Verify(s => s.GetAccountsAsync("MSFT", It.IsAny<CancellationToken>()), Times.Once);
		}

		[Fact]
		public async Task LocalReady_AllHoldingsMethods_ShouldUseLocal_AndNeverTouchServer()
		{
			var selector = new DataScopeSelector(CreateSyncState(localDataReady: true));
			var local = new Mock<IHoldingsDataService>();
			var server = new Mock<IHoldingsDataService>();

			var holdings = new List<HoldingDisplayModel>();
			var priceHistory = new List<HoldingPriceHistoryPoint>();
			var bulkHistory = new Dictionary<string, List<HoldingPriceHistoryPoint>>();
			var portfolioHistory = new List<PortfolioValueHistoryPoint>();
			var start = new DateOnly(2024, 1, 1);
			var end = new DateOnly(2024, 12, 31);

			local.Setup(h => h.GetHoldingAsync("MSFT", It.IsAny<CancellationToken>())).ReturnsAsync((HoldingDisplayModel?)null);
			local.Setup(h => h.GetHoldingsAsync(It.IsAny<CancellationToken>())).ReturnsAsync(holdings);
			local.Setup(h => h.GetHoldingsAsync(3, It.IsAny<CancellationToken>())).ReturnsAsync(holdings);
			local.Setup(h => h.GetHoldingPriceHistoryAsync("MSFT", start, end, It.IsAny<CancellationToken>())).ReturnsAsync(priceHistory);
			local.Setup(h => h.GetHoldingPriceHistoryBulkAsync(It.IsAny<IEnumerable<string>>(), start, end, It.IsAny<CancellationToken>())).ReturnsAsync(bulkHistory);
			local.Setup(h => h.GetPortfolioValueHistoryAsync(start, end, null, It.IsAny<CancellationToken>())).ReturnsAsync(portfolioHistory);

			var cut = new HoldingsDataServiceFallback(selector, local.Object, server.Object);

			(await cut.GetHoldingAsync("MSFT", TestContext.Current.CancellationToken)).Should().BeNull();
			(await cut.GetHoldingsAsync(TestContext.Current.CancellationToken)).Should().BeSameAs(holdings);
			(await cut.GetHoldingsAsync(3, TestContext.Current.CancellationToken)).Should().BeSameAs(holdings);
			(await cut.GetHoldingPriceHistoryAsync("MSFT", start, end, TestContext.Current.CancellationToken)).Should().BeSameAs(priceHistory);
			(await cut.GetHoldingPriceHistoryBulkAsync(["MSFT"], start, end, TestContext.Current.CancellationToken)).Should().BeSameAs(bulkHistory);
			(await cut.GetPortfolioValueHistoryAsync(start, end, null, TestContext.Current.CancellationToken)).Should().BeSameAs(portfolioHistory);

			server.Invocations.Should().BeEmpty("no server call may happen while the scope decided Local");
		}

		[Fact]
		public async Task LocalReady_AllAccountMethods_ShouldUseLocal_AndNeverTouchServer()
		{
			var selector = new DataScopeSelector(CreateSyncState(localDataReady: true));
			var local = new Mock<IAccountDataService>();
			var server = new Mock<IAccountDataService>();

			var accounts = new List<Account> { new("Local broker") };
			var history = new List<AccountValueHistoryPoint>();
			var symbols = new List<string> { "MSFT" };
			var taxRows = new List<TaxReportRow>();
			var minDate = new DateOnly(2020, 1, 1);

			local.Setup(s => s.GetAccountInfo()).ReturnsAsync(accounts);
			local.Setup(s => s.GetAccountByIdAsync(7)).ReturnsAsync(accounts[0]);
			local.Setup(s => s.GetAccountValueHistoryAsync(It.IsAny<DateOnly>(), It.IsAny<DateOnly>(), It.IsAny<CancellationToken>())).ReturnsAsync(history);
			local.Setup(s => s.GetMinDateAsync(It.IsAny<CancellationToken>())).ReturnsAsync(minDate);
			local.Setup(s => s.GetAccountsAsync(It.IsAny<string?>(), It.IsAny<CancellationToken>())).ReturnsAsync(accounts);
			local.Setup(s => s.GetSymbolProfilesAsync(It.IsAny<int?>(), It.IsAny<CancellationToken>())).ReturnsAsync(symbols);
			local.Setup(s => s.GetTaxReportAsync(It.IsAny<CancellationToken>())).ReturnsAsync(taxRows);

			var cut = new AccountDataServiceFallback(selector, local.Object, server.Object);

			(await cut.GetAccountInfo()).Should().BeSameAs(accounts);
			(await cut.GetAccountByIdAsync(7)).Should().BeSameAs(accounts[0]);
			(await cut.GetAccountValueHistoryAsync(minDate, minDate, TestContext.Current.CancellationToken)).Should().BeSameAs(history);
			(await cut.GetMinDateAsync(TestContext.Current.CancellationToken)).Should().Be(minDate);
			(await cut.GetAccountsAsync("MSFT", TestContext.Current.CancellationToken)).Should().BeSameAs(accounts);
			(await cut.GetSymbolProfilesAsync(null, TestContext.Current.CancellationToken)).Should().BeSameAs(symbols);
			(await cut.GetTaxReportAsync(TestContext.Current.CancellationToken)).Should().BeSameAs(taxRows);

			server.Invocations.Should().BeEmpty("no server call may happen while the scope decided Local");
		}

		[Fact]
		public async Task LocalNotReady_AllHoldingsMethods_ShouldUseServer_AndNeverTouchLocal()
		{
			var selector = new DataScopeSelector(CreateSyncState(localDataReady: false));
			var local = new Mock<IHoldingsDataService>();
			var server = new Mock<IHoldingsDataService>();

			var holdings = new List<HoldingDisplayModel>();
			var priceHistory = new List<HoldingPriceHistoryPoint>();
			var bulkHistory = new Dictionary<string, List<HoldingPriceHistoryPoint>>();
			var portfolioHistory = new List<PortfolioValueHistoryPoint>();
			var start = new DateOnly(2024, 1, 1);
			var end = new DateOnly(2024, 12, 31);

			server.Setup(h => h.GetHoldingAsync("MSFT", It.IsAny<CancellationToken>())).ReturnsAsync((HoldingDisplayModel?)null);
			server.Setup(h => h.GetHoldingsAsync(It.IsAny<CancellationToken>())).ReturnsAsync(holdings);
			server.Setup(h => h.GetHoldingsAsync(3, It.IsAny<CancellationToken>())).ReturnsAsync(holdings);
			server.Setup(h => h.GetHoldingPriceHistoryAsync("MSFT", start, end, It.IsAny<CancellationToken>())).ReturnsAsync(priceHistory);
			server.Setup(h => h.GetHoldingPriceHistoryBulkAsync(It.IsAny<IEnumerable<string>>(), start, end, It.IsAny<CancellationToken>())).ReturnsAsync(bulkHistory);
			server.Setup(h => h.GetPortfolioValueHistoryAsync(start, end, null, It.IsAny<CancellationToken>())).ReturnsAsync(portfolioHistory);

			var cut = new HoldingsDataServiceFallback(selector, local.Object, server.Object);

			(await cut.GetHoldingAsync("MSFT", TestContext.Current.CancellationToken)).Should().BeNull();
			(await cut.GetHoldingsAsync(TestContext.Current.CancellationToken)).Should().BeSameAs(holdings);
			(await cut.GetHoldingsAsync(3, TestContext.Current.CancellationToken)).Should().BeSameAs(holdings);
			(await cut.GetHoldingPriceHistoryAsync("MSFT", start, end, TestContext.Current.CancellationToken)).Should().BeSameAs(priceHistory);
			(await cut.GetHoldingPriceHistoryBulkAsync(["MSFT"], start, end, TestContext.Current.CancellationToken)).Should().BeSameAs(bulkHistory);
			(await cut.GetPortfolioValueHistoryAsync(start, end, null, TestContext.Current.CancellationToken)).Should().BeSameAs(portfolioHistory);

			local.Invocations.Should().BeEmpty("no local call may happen while the scope decided Server");
		}

		[Fact]
		public async Task TransactionServiceFallback_ShouldDelegatePerScope_AndNeverCrossSources()
		{
			var serverScope = new DataScopeSelector(CreateSyncState(localDataReady: false));
			var localScope = new DataScopeSelector(CreateSyncState(localDataReady: true));

			var parameters = new TransactionQueryParameters();
			var serverResult = new PaginatedTransactionResult { TotalCount = 2 };
			var localResult = new PaginatedTransactionResult { TotalCount = 1 };
			var serverTypes = new List<string> { "Buy", "Sell" };
			var localTypes = new List<string> { "Buy" };

			var local = new Mock<ITransactionService>();
			var server = new Mock<ITransactionService>();
			server.Setup(s => s.GetTransactionsPaginatedAsync(parameters, It.IsAny<CancellationToken>())).ReturnsAsync(serverResult);
			local.Setup(s => s.GetTransactionsPaginatedAsync(parameters, It.IsAny<CancellationToken>())).ReturnsAsync(localResult);
			server.Setup(s => s.GetTransactionTypesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(serverTypes);
			local.Setup(s => s.GetTransactionTypesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(localTypes);

			var serverCut = new TransactionServiceFallback(serverScope, local.Object, server.Object);
			var localCut = new TransactionServiceFallback(localScope, local.Object, server.Object);

			(await serverCut.GetTransactionsPaginatedAsync(parameters, TestContext.Current.CancellationToken)).Should().BeSameAs(serverResult);
			(await serverCut.GetTransactionTypesAsync(TestContext.Current.CancellationToken)).Should().BeSameAs(serverTypes);
			(await localCut.GetTransactionsPaginatedAsync(parameters, TestContext.Current.CancellationToken)).Should().BeSameAs(localResult);
			(await localCut.GetTransactionTypesAsync(TestContext.Current.CancellationToken)).Should().BeSameAs(localTypes);

			local.Verify(s => s.GetTransactionsPaginatedAsync(parameters, It.IsAny<CancellationToken>()), Times.Once);
			local.Verify(s => s.GetTransactionTypesAsync(It.IsAny<CancellationToken>()), Times.Once);
			server.Verify(s => s.GetTransactionsPaginatedAsync(parameters, It.IsAny<CancellationToken>()), Times.Once);
			server.Verify(s => s.GetTransactionTypesAsync(It.IsAny<CancellationToken>()), Times.Once);
		}

		[Fact]
		public async Task PriceTargetsServiceFallback_ShouldDelegatePerScope_AndNeverCrossSources()
		{
			var serverScope = new DataScopeSelector(CreateSyncState(localDataReady: false));
			var localScope = new DataScopeSelector(CreateSyncState(localDataReady: true));

			var targets = new List<PriceTargetDisplayModel>();
			var target = new PriceTargetDisplayModel { Symbol = "MSFT" };
			var holdingTargets = new List<HoldingPriceTargetDisplayModel>();
			var localTargets = new List<PriceTargetDisplayModel> { new() { Symbol = "IBM" } };
			var localHoldingTargets = new List<HoldingPriceTargetDisplayModel>();

			var local = new Mock<IPriceTargetsService>();
			var server = new Mock<IPriceTargetsService>();
			server.Setup(s => s.GetPriceTargetsAsync(It.IsAny<CancellationToken>())).ReturnsAsync(targets);
			server.Setup(s => s.GetPriceTargetForSymbolAsync("MSFT", It.IsAny<CancellationToken>())).ReturnsAsync(target);
			server.Setup(s => s.GetHoldingsPriceTargetsAsync(It.IsAny<CancellationToken>())).ReturnsAsync(holdingTargets);
			local.Setup(s => s.GetPriceTargetsAsync(It.IsAny<CancellationToken>())).ReturnsAsync(localTargets);
			local.Setup(s => s.GetPriceTargetForSymbolAsync("MSFT", It.IsAny<CancellationToken>())).ReturnsAsync((PriceTargetDisplayModel?)null);
			local.Setup(s => s.GetHoldingsPriceTargetsAsync(It.IsAny<CancellationToken>())).ReturnsAsync(localHoldingTargets);

			var serverCut = new PriceTargetsServiceFallback(serverScope, local.Object, server.Object);
			var localCut = new PriceTargetsServiceFallback(localScope, local.Object, server.Object);

			(await serverCut.GetPriceTargetsAsync(TestContext.Current.CancellationToken)).Should().BeSameAs(targets);
			(await serverCut.GetPriceTargetForSymbolAsync("MSFT", TestContext.Current.CancellationToken)).Should().BeSameAs(target);
			(await serverCut.GetHoldingsPriceTargetsAsync(TestContext.Current.CancellationToken)).Should().BeSameAs(holdingTargets);
			(await localCut.GetPriceTargetsAsync(TestContext.Current.CancellationToken)).Should().BeSameAs(localTargets);
			(await localCut.GetPriceTargetForSymbolAsync("MSFT", TestContext.Current.CancellationToken)).Should().BeNull();
			(await localCut.GetHoldingsPriceTargetsAsync(TestContext.Current.CancellationToken)).Should().BeSameAs(localHoldingTargets);
		}

		[Fact]
		public async Task DataIssuesServiceFallback_ShouldDelegatePerScope_AndNeverCrossSources()
		{
			var serverScope = new DataScopeSelector(CreateSyncState(localDataReady: false));
			var localScope = new DataScopeSelector(CreateSyncState(localDataReady: true));

			var serverIssues = new List<DataIssueDisplayModel>();
			var localIssues = new List<DataIssueDisplayModel>();

			var local = new Mock<IDataIssuesService>();
			var server = new Mock<IDataIssuesService>();
			server.Setup(s => s.GetActivitiesWithoutHoldingsAsync(It.IsAny<CancellationToken>())).ReturnsAsync(serverIssues);
			local.Setup(s => s.GetActivitiesWithoutHoldingsAsync(It.IsAny<CancellationToken>())).ReturnsAsync(localIssues);

			var serverCut = new DataIssuesServiceFallback(serverScope, local.Object, server.Object);
			var localCut = new DataIssuesServiceFallback(localScope, local.Object, server.Object);

			(await serverCut.GetActivitiesWithoutHoldingsAsync(TestContext.Current.CancellationToken)).Should().BeSameAs(serverIssues);
			(await localCut.GetActivitiesWithoutHoldingsAsync(TestContext.Current.CancellationToken)).Should().BeSameAs(localIssues);
		}

		[Fact]
		public async Task DividendsServiceFallback_ShouldDelegatePerScope_AndNeverCrossSources()
		{
			var serverScope = new DataScopeSelector(CreateSyncState(localDataReady: false));
			var localScope = new DataScopeSelector(CreateSyncState(localDataReady: true));

			var serverDividends = new List<DividendModel>();
			var localDividends = new List<DividendModel>();

			var local = new Mock<IDividendsService>();
			var server = new Mock<IDividendsService>();
			server.Setup(s => s.GetDividendsAsync(It.IsAny<DateOnly?>(), It.IsAny<DateOnly?>())).ReturnsAsync(serverDividends);
			local.Setup(s => s.GetDividendsAsync(It.IsAny<DateOnly?>(), It.IsAny<DateOnly?>())).ReturnsAsync(localDividends);

			var serverCut = new DividendsServiceFallback(serverScope, local.Object, server.Object);
			var localCut = new DividendsServiceFallback(localScope, local.Object, server.Object);

			(await serverCut.GetDividendsAsync()).Should().BeSameAs(serverDividends);
			(await localCut.GetDividendsAsync(new DateOnly(2026, 1, 1), null)).Should().BeSameAs(localDividends);
		}
	}
}