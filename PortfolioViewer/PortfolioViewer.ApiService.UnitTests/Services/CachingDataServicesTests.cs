using AwesomeAssertions;
using GhostfolioSidekick.Model;
using GhostfolioSidekick.Model.Accounts;
using GhostfolioSidekick.PortfolioViewer.ApiService.Services;
using GhostfolioSidekick.PortfolioViewer.WASM.Data.Models;
using GhostfolioSidekick.PortfolioViewer.WASM.Data.Services;
using Microsoft.Extensions.Caching.Memory;
using Moq;
using Xunit.v3;

namespace GhostfolioSidekick.PortfolioViewer.ApiService.UnitTests.Services
{
	/// <summary>
	/// Tests for the server-side caching decorators: repeated calls for the same arguments must be served
	/// from IMemoryCache (the inner service is hit once), while different arguments stay separate entries.
	/// </summary>
	public class CachingDataServicesTests
	{
		private readonly IMemoryCache _cache = new MemoryCache(new MemoryCacheOptions());

		private static TaxReportRow CreateTaxReportRow() => new()
		{
			Year = 2026,
			AccountId = 1,
			AccountName = "Broker",
			AssetValue = Money.Zero(Currency.EUR),
			CashBalance = Money.Zero(Currency.EUR),
			TotalValue = Money.Zero(Currency.EUR),
		};

		[Fact]
		public async Task CachingAccountDataService_TaxReport_RepeatedCallIsServedFromCache()
		{
			var inner = new Mock<IAccountDataService>();
			_ = inner.Setup(x => x.GetTaxReportAsync(It.IsAny<CancellationToken>()))
				.ReturnsAsync([CreateTaxReportRow()]);
			var service = new CachingAccountDataService(inner.Object, _cache);

			var first = await service.GetTaxReportAsync(TestContext.Current.CancellationToken);
			var second = await service.GetTaxReportAsync(TestContext.Current.CancellationToken);

			inner.Verify(x => x.GetTaxReportAsync(It.IsAny<CancellationToken>()), Times.Once);
			second.Should().BeSameAs(first);
		}

		[Fact]
		public async Task CachingAccountDataService_ValueHistory_RepeatedCallIsServedFromCache()
		{
			var points = new List<AccountValueHistoryPoint>();
			var inner = new Mock<IAccountDataService>();
			_ = inner.Setup(x => x.GetAccountValueHistoryAsync(new DateOnly(2026, 1, 1), new DateOnly(2026, 12, 31), It.IsAny<CancellationToken>()))
				.ReturnsAsync(points);
			var service = new CachingAccountDataService(inner.Object, _cache);

			var first = await service.GetAccountValueHistoryAsync(new DateOnly(2026, 1, 1), new DateOnly(2026, 12, 31), TestContext.Current.CancellationToken);
			var second = await service.GetAccountValueHistoryAsync(new DateOnly(2026, 1, 1), new DateOnly(2026, 12, 31), TestContext.Current.CancellationToken);

			inner.Verify(x => x.GetAccountValueHistoryAsync(new DateOnly(2026, 1, 1), new DateOnly(2026, 12, 31), It.IsAny<CancellationToken>()), Times.Once);
			second.Should().BeSameAs(first);
		}

		[Fact]
		public async Task CachingHoldingsDataService_Holdings_RepeatedCallIsServedFromCache()
		{
			var holdings = new List<HoldingDisplayModel>();
			var inner = new Mock<IHoldingsDataService>();
			_ = inner.Setup(x => x.GetHoldingsAsync(It.IsAny<CancellationToken>()))
				.ReturnsAsync(holdings);
			var service = new CachingHoldingsDataService(inner.Object, _cache);

			var first = await service.GetHoldingsAsync(TestContext.Current.CancellationToken);
			var second = await service.GetHoldingsAsync(TestContext.Current.CancellationToken);

			inner.Verify(x => x.GetHoldingsAsync(It.IsAny<CancellationToken>()), Times.Once);
			second.Should().BeSameAs(first);
		}

		[Fact]
		public async Task CachingHoldingsDataService_GetHolding_IsServedFromCachedHoldingsList()
		{
			var holdings = new List<HoldingDisplayModel> { Holding("MSFT") };
			var inner = new Mock<IHoldingsDataService>();
			_ = inner.Setup(x => x.GetHoldingsAsync(It.IsAny<CancellationToken>()))
				.ReturnsAsync(holdings);
			var service = new CachingHoldingsDataService(inner.Object, _cache);

			// Case-insensitive symbol match, served from the cached list.
			var first = await service.GetHoldingAsync("msft", TestContext.Current.CancellationToken);
			var second = await service.GetHoldingAsync("MSFT", TestContext.Current.CancellationToken);

			first.Should().NotBeNull();
			first!.Symbols.Should().BeEquivalentTo(["MSFT"]);
			second.Should().BeSameAs(first);

			// The cached holdings list is the only inner call — the expensive per-symbol lookup
			// (which recomputes the entire portfolio) must never be used.
			inner.Verify(x => x.GetHoldingsAsync(It.IsAny<CancellationToken>()), Times.Once);
			inner.Verify(x => x.GetHoldingAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
		}

		[Fact]
		public async Task CachingHoldingsDataService_GetHolding_UnknownSymbol_ReturnsNull()
		{
			var inner = new Mock<IHoldingsDataService>();
			_ = inner.Setup(x => x.GetHoldingsAsync(It.IsAny<CancellationToken>()))
				.ReturnsAsync(new List<HoldingDisplayModel> { Holding("MSFT") });
			var service = new CachingHoldingsDataService(inner.Object, _cache);

			var result = await service.GetHoldingAsync("TSLA", TestContext.Current.CancellationToken);

			result.Should().BeNull();
		}

		private static HoldingDisplayModel Holding(params string[] symbols) => new()
		{
			Symbols = [.. symbols],
			CurrentValue = Money.Zero(Currency.EUR),
			AveragePrice = Money.Zero(Currency.EUR),
			CurrentPrice = Money.Zero(Currency.EUR),
			GainLoss = Money.Zero(Currency.EUR),
		};

		[Fact]
		public async Task CachingHoldingsDataService_DifferentAccountIds_AreSeparateCacheEntries()
		{
			var inner = new Mock<IHoldingsDataService>();
			_ = inner.Setup(x => x.GetHoldingsAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()))
				.ReturnsAsync(new List<HoldingDisplayModel>());
			var service = new CachingHoldingsDataService(inner.Object, _cache);

			_ = await service.GetHoldingsAsync(1, TestContext.Current.CancellationToken);
			_ = await service.GetHoldingsAsync(2, TestContext.Current.CancellationToken);

			inner.Verify(x => x.GetHoldingsAsync(1, It.IsAny<CancellationToken>()), Times.Once);
			inner.Verify(x => x.GetHoldingsAsync(2, It.IsAny<CancellationToken>()), Times.Once);
		}

		[Fact]
		public async Task CachingHoldingsDataService_BulkPriceHistory_SameSymbolsDifferentOrder_ShareCacheEntry()
		{
			var inner = new Mock<IHoldingsDataService>();
			_ = inner.Setup(x => x.GetHoldingPriceHistoryBulkAsync(It.IsAny<IEnumerable<string>>(), It.IsAny<DateOnly>(), It.IsAny<DateOnly>(), It.IsAny<CancellationToken>()))
				.ReturnsAsync(new Dictionary<string, List<HoldingPriceHistoryPoint>>());
			var service = new CachingHoldingsDataService(inner.Object, _cache);

			var start = new DateOnly(2026, 1, 1);
			var end = new DateOnly(2026, 12, 31);
			_ = await service.GetHoldingPriceHistoryBulkAsync(["AAPL", "MSFT"], start, end, TestContext.Current.CancellationToken);
			_ = await service.GetHoldingPriceHistoryBulkAsync(["MSFT", "AAPL"], start, end, TestContext.Current.CancellationToken);

			inner.Verify(
				x => x.GetHoldingPriceHistoryBulkAsync(It.IsAny<IEnumerable<string>>(), start, end, It.IsAny<CancellationToken>()),
				Times.Once);
		}

		[Fact]
		public async Task CachingAccountDataService_PassthroughMethods_DelegateToInner()
		{
			// The cheap methods are pass-throughs (only value history and the tax report are cached).
			var inner = new Mock<IAccountDataService>();
			var accounts = new List<Account> { new("Broker") };
			_ = inner.Setup(x => x.GetAccountInfo()).ReturnsAsync(accounts);
			_ = inner.Setup(x => x.GetAccountByIdAsync(7)).ReturnsAsync(accounts[0]);
			_ = inner.Setup(x => x.GetMinDateAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new DateOnly(2020, 1, 1));
			_ = inner.Setup(x => x.GetAccountsAsync(It.IsAny<string?>(), It.IsAny<CancellationToken>())).ReturnsAsync(accounts);
			_ = inner.Setup(x => x.GetSymbolProfilesAsync(It.IsAny<int?>(), It.IsAny<CancellationToken>())).ReturnsAsync(new List<string> { "MSFT" });
			var service = new CachingAccountDataService(inner.Object, _cache);

			(await service.GetAccountInfo()).Should().BeSameAs(accounts);
			(await service.GetAccountByIdAsync(7)).Should().BeSameAs(accounts[0]);
			(await service.GetMinDateAsync(TestContext.Current.CancellationToken)).Should().Be(new DateOnly(2020, 1, 1));
			(await service.GetAccountsAsync("MSFT", TestContext.Current.CancellationToken)).Should().BeSameAs(accounts);
			(await service.GetSymbolProfilesAsync(null, TestContext.Current.CancellationToken)).Should().BeEquivalentTo(["MSFT"]);

			inner.Verify(x => x.GetAccountInfo(), Times.Once);
			inner.Verify(x => x.GetAccountByIdAsync(7), Times.Once);
			inner.Verify(x => x.GetAccountsAsync("MSFT", It.IsAny<CancellationToken>()), Times.Once);
			inner.Verify(x => x.GetSymbolProfilesAsync(null, It.IsAny<CancellationToken>()), Times.Once);
		}
	}
}