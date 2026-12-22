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

			var syncState = new SyncStateService(tracking.Object);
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
		public async Task OneScope_Decision_ShouldDriveAllDecorators_Consistently()
		{
			// The same selector instance is the whole scope: both decorators must read from Server.
			var selector = new DataScopeSelector(CreateSyncState(localDataReady: false));

			// Distinct list instances distinguish the sources; HoldingDisplayModel has required
			// properties, so identity (not content) is the discriminator here.
			var localAccounts = new List<Account> { new("Local broker") };
			var serverAccounts = new List<Account> { new("Server broker") };
			var localHoldings = new List<HoldingDisplayModel>();
			var serverHoldings = new List<HoldingDisplayModel>();

			var localAccountService = new Mock<IAccountDataService>();
			localAccountService.Setup(s => s.GetAccountInfo()).ReturnsAsync(localAccounts);
			var serverAccountService = new Mock<IAccountDataService>();
			serverAccountService.Setup(s => s.GetAccountInfo()).ReturnsAsync(serverAccounts);

			var localHoldingsService = new Mock<IHoldingsDataService>();
			localHoldingsService.Setup(h => h.GetHoldingsAsync(It.IsAny<CancellationToken>())).ReturnsAsync(localHoldings);
			var serverHoldingsService = new Mock<IHoldingsDataService>();
			serverHoldingsService.Setup(h => h.GetHoldingsAsync(It.IsAny<CancellationToken>())).ReturnsAsync(serverHoldings);

			var accountCut = new AccountDataServiceFallback(selector, localAccountService.Object, serverAccountService.Object);
			var holdingsCut = new HoldingsDataServiceFallback(selector, localHoldingsService.Object, serverHoldingsService.Object);

			var accounts = await accountCut.GetAccountInfo();
			var holdings = await holdingsCut.GetHoldingsAsync(TestContext.Current.CancellationToken);

			accounts.Should().BeSameAs(serverAccounts);
			holdings.Should().BeSameAs(serverHoldings);
			localAccountService.Invocations.Should().BeEmpty();
			localHoldingsService.Invocations.Should().BeEmpty();
		}
	}
}