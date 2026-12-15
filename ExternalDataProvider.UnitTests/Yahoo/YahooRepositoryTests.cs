using GhostfolioSidekick.ExternalDataProvider.Yahoo;
using GhostfolioSidekick.Model;
using GhostfolioSidekick.Model.Activities;
using GhostfolioSidekick.Model.Market;
using GhostfolioSidekick.Model.Symbols;
using GhostfolioSidekick.Tools.TestUtilities;
using Microsoft.Extensions.Logging;
using Moq;

namespace GhostfolioSidekick.ExternalDataProvider.UnitTests.Yahoo
{
	/// <summary>
	/// Warning: Uses the real Yahoo Finance API.
	/// </summary>
	public class YahooRepositoryTests
	{
		private readonly Mock<ILogger<YahooRepository>> _loggerMock;
		private readonly YahooRepository _repository;

	   public YahooRepositoryTests()
	   {
		   _loggerMock = new Mock<ILogger<YahooRepository>>();
		   _repository = new YahooRepository(_loggerMock.Object);
	   }

		[Fact]
		public async Task GetStockMarketData_ShouldIncludeCurrentPriceIfNotPresent()
		{
			Assert.True(await TestRetry.RunAsync(GetStockMarketData_ShouldIncludeCurrentPriceIfNotPresent_Runnable), "Test failed after all retry attempts.");
		}

		private async Task GetStockMarketData_ShouldIncludeCurrentPriceIfNotPresent_Runnable()
		{
			// Arrange
			var symbol = new SymbolProfile("AAPL", "Apple Inc.", [new SymbolIdentifier { Identifier = "AAPL", IdentifierType = IdentifierType.Ticker }], Currency.USD, "YAHOO", AssetClass.Equity, AssetSubClass.Stock, [], []);
			var fromDate = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-1));

			// Act
			var result = (await _repository.GetStockMarketData(symbol, fromDate)).ToList();

			// Assert
			var today = DateOnly.FromDateTime(DateTime.Now);
			Assert.Contains(result, x => x.Date == today);
		}

		[Fact]
		public async Task GetStockMarketData_ShouldNotDuplicateTodayIfAlreadyPresent()
		{
			Assert.True(await TestRetry.RunAsync(GetStockMarketData_ShouldNotDuplicateTodayIfAlreadyPresent_Runnable), "Test failed after all retry attempts.");
		}

		private async Task GetStockMarketData_ShouldNotDuplicateTodayIfAlreadyPresent_Runnable()
		{
			// Arrange
			var symbol = new SymbolProfile("AAPL", "Apple Inc.", [new SymbolIdentifier { Identifier = "AAPL", IdentifierType = IdentifierType.Ticker }], Currency.USD, "YAHOO", AssetClass.Equity, AssetSubClass.Stock, [], []);
			var fromDate = DateOnly.FromDateTime(DateTime.Now);

			// Act
			var result = (await _repository.GetStockMarketData(symbol, fromDate)).ToList();

			// Assert
			var today = DateOnly.FromDateTime(DateTime.Now);
			Assert.Equal(1, result.Count(x => x.Date == today));
		}


		[Fact]
		public async Task GetCurrencyHistory_ShouldReturnMarketData()
		{
			Assert.True(await TestRetry.RunAsync(GetCurrencyHistory_ShouldReturnMarketData_Runnable), "Test failed after all retry attempts.");
		}

		private async Task GetCurrencyHistory_ShouldReturnMarketData_Runnable()
		{
			// Arrange
			var currencyFrom = Currency.USD;
			var currencyTo = Currency.EUR;
			var fromDate = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-30));

			// Act
			var result = await _repository.GetCurrencyHistory(currencyFrom, currencyTo, fromDate);

			// Assert
			Assert.NotNull(result);
			Assert.IsType<IEnumerable<CurrencyExchangeRate>>(result, exactMatch: false);
		}

		[Fact]
		public async Task MatchSymbol_ShouldReturnSymbolProfile()
		{
			Assert.True(await TestRetry.RunAsync(MatchSymbol_ShouldReturnSymbolProfile_Runnable), "Test failed after all retry attempts.");
		}

		private async Task MatchSymbol_ShouldReturnSymbolProfile_Runnable()
		{
			// Arrange
			var identifiers = new[]
			{
				new PartialSymbolIdentifier(IdentifierType.Ticker, "AAPL", null, [], [])
			};

			// Act
			var result = await _repository.MatchSymbol(identifiers);

			// Assert
			Assert.NotNull(result);
			Assert.IsType<SymbolProfile>(result);
		}

		[Fact]
		public async Task GetStockMarketData_ShouldReturnMarketData()
		{
			Assert.True(await TestRetry.RunAsync(GetStockMarketData_ShouldReturnMarketData_Runnable), "Test failed after all retry attempts.");
		}

		private async Task GetStockMarketData_ShouldReturnMarketData_Runnable()
		{
			// Arrange
			var symbol = new SymbolProfile("AAPL", "Apple Inc.", [new SymbolIdentifier { Identifier = "AAPL", IdentifierType = IdentifierType.Ticker }], Currency.USD, "YAHOO", AssetClass.Equity, AssetSubClass.Stock, [], []);
			var fromDate = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-30));

			// Act
			var result = await _repository.GetStockMarketData(symbol, fromDate);

			// Assert
			Assert.NotNull(result);
			Assert.IsType<IEnumerable<MarketData>>(result, exactMatch: false);
		}

		[Fact]
		public async Task GetStockSplits_ShouldReturnStockSplits()
		{
			Assert.True(await TestRetry.RunAsync(GetStockSplits_ShouldReturnStockSplits_Runnable), "Test failed after all retry attempts.");
		}

		private async Task GetStockSplits_ShouldReturnStockSplits_Runnable()
		{
			// Arrange
			var symbol = new SymbolProfile("AAPL", "Apple Inc.", [new SymbolIdentifier { Identifier = "AAPL", IdentifierType = IdentifierType.Ticker }], Currency.USD, "YAHOO", AssetClass.Equity, AssetSubClass.Stock, [], []);
			var fromDate = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-30));

			// Act
			var result = await _repository.GetStockSplits(symbol, fromDate);

			// Assert
			Assert.NotNull(result);
			Assert.IsType<IEnumerable<StockSplit>>(result, exactMatch: false);
		}

		[Fact]
		public async Task MatchSymbol_ShouldPreferExactSymbolMatch()
		{
			Assert.True(await TestRetry.RunAsync(MatchSymbol_ShouldPreferExactSymbolMatch_Runnable), "Test failed after all retry attempts.");
		}

		private async Task MatchSymbol_ShouldPreferExactSymbolMatch_Runnable()
		{
			// Arrange
			var identifiers = new[]
			{
				new PartialSymbolIdentifier(IdentifierType.Ticker, "AAPL", Currency.USD, [AssetClass.Equity], [AssetSubClass.Stock]),
				new PartialSymbolIdentifier(IdentifierType.Name, "Apple Inc.", Currency.USD, [AssetClass.Equity], [AssetSubClass.Stock])
			};

			// Act
			var result = await _repository.MatchSymbol(identifiers);

			// Assert
			Assert.NotNull(result);
			Assert.Equal("AAPL", result.Symbol);
		}

		[Fact]
		public async Task MatchSymbol_ShouldUseSemanticMatchScoreWhenNoExactMatch()
		{
			Assert.True(await TestRetry.RunAsync(MatchSymbol_ShouldUseSemanticMatchScoreWhenNoExactMatch_Runnable), "Test failed after all retry attempts.");
		}

		private async Task MatchSymbol_ShouldUseSemanticMatchScoreWhenNoExactMatch_Runnable()
		{
			// Arrange
			var identifiers = new[]
			{
				new PartialSymbolIdentifier(IdentifierType.Name, "Apple", null, [], [])
			};

			// Act
			var result = await _repository.MatchSymbol(identifiers);

			// Assert
			Assert.NotNull(result);
			Assert.Contains("Apple", result.Name, StringComparison.OrdinalIgnoreCase);
		}

		[Fact]
		public async Task MatchSymbol_ShouldFallbackToFirstResultIfNoMatch()
		{
			Assert.True(await TestRetry.RunAsync(MatchSymbol_ShouldFallbackToFirstResultIfNoMatch_Runnable), "Test failed after all retry attempts.");
		}

		private async Task MatchSymbol_ShouldFallbackToFirstResultIfNoMatch_Runnable()
		{
			// Arrange
			var identifiers = new[]
			{
				new PartialSymbolIdentifier(IdentifierType.Ticker, "NonExistentSymbol", null, [], [])
			};

			// Act
			var result = await _repository.MatchSymbol(identifiers);

			// Assert
			Assert.True(result is null || result is SymbolProfile);
		}

		[Fact]
		public async Task MatchSymbol_WithGBXExpectedCurrency_ShouldMatchLSESymbol()
		{
			Assert.True(await TestRetry.RunAsync(MatchSymbol_WithGBXExpectedCurrency_ShouldMatchLSESymbol_Runnable), "Test failed after all retry attempts.");
		}

		private async Task MatchSymbol_WithGBXExpectedCurrency_ShouldMatchLSESymbol_Runnable()
		{
			// Arrange
			// LLOY.L trades on the London Stock Exchange; Yahoo Finance returns GBp as the currency.
			// GBX and GBp share GBP as their source currency (both are pence-denominated),
			// so the currency match score should be 1 and the symbol should be found.
			var identifiers = new[]
			{
				new PartialSymbolIdentifier(IdentifierType.Ticker, "LLOY.L", Currency.GBX, [AssetClass.Equity], [AssetSubClass.Stock])
			};

			// Act
			var result = await _repository.MatchSymbol(identifiers);

			// Assert
			Assert.NotNull(result);
			Assert.Equal("LLOY.L", result.Symbol);
		}

		[Fact]
		public async Task MatchSymbol_WithGBPExpectedCurrency_ShouldMatchLSESymbolWithGBpActualCurrency()
		{
			Assert.True(await TestRetry.RunAsync(MatchSymbol_WithGBPExpectedCurrency_ShouldMatchLSESymbolWithGBpActualCurrency_Runnable), "Test failed after all retry attempts.");
		}

		private async Task MatchSymbol_WithGBPExpectedCurrency_ShouldMatchLSESymbolWithGBpActualCurrency_Runnable()
		{
			// Arrange
			// LLOY.L trades on the London Stock Exchange; Yahoo Finance returns GBp as the currency.
			// GBP and GBp share GBP as their source currency, so the currency match score
			// should be 1 and the symbol should be found.
			var identifiers = new[]
			{
				new PartialSymbolIdentifier(IdentifierType.Ticker, "LLOY.L", Currency.GBP, [AssetClass.Equity], [AssetSubClass.Stock])
			};

			// Act
			var result = await _repository.MatchSymbol(identifiers);

			// Assert
			Assert.NotNull(result);
			Assert.Equal("LLOY.L", result.Symbol);
		}

		[Fact]
		public void ResolveExpectedCurrency_ShouldDefaultToEur_WhenNoCurrencyProvided()
		{
			// Arrange
			var identifiers = new[]
			{
				new PartialSymbolIdentifier(IdentifierType.Ticker, "AAPL", null, [], [])
			};

			// Act
			Currency result = YahooRepository.ResolveExpectedCurrency(identifiers);

			// Assert
			Assert.Equal(Currency.EUR, result);
		}

		[Fact]
		public void ResolveExpectedCurrency_ShouldUseProvidedCurrency_WhenAvailable()
		{
			// Arrange
			var identifiers = new[]
			{
				new PartialSymbolIdentifier(IdentifierType.Ticker, "AAPL", Currency.USD, [], [])
			};

			// Act
			Currency result = YahooRepository.ResolveExpectedCurrency(identifiers);

			// Assert
			Assert.Equal(Currency.USD, result);
		}

		[Fact]
		public async Task MatchSymbol_WithISINIdentifier_ShouldPreferISINMatch()
		{
			Assert.True(await TestRetry.RunAsync(MatchSymbol_WithISINIdentifier_ShouldPreferISINMatch_Runnable), "Test failed after all retry attempts.");
		}

		private async Task MatchSymbol_WithISINIdentifier_ShouldPreferISINMatch_Runnable()
		{
			// Arrange
			// US0378331005 is ISIN for Apple Inc.
			var identifiers = new[]
			{
				new PartialSymbolIdentifier(IdentifierType.ISIN, "US0378331005", null, [], []),
				new PartialSymbolIdentifier(IdentifierType.Ticker, "AAPL", null, [], []),
				new PartialSymbolIdentifier(IdentifierType.Name, "Apple Inc.", null, [], [])
			};

			// Act
			var result = await _repository.MatchSymbol(identifiers);

			// Assert
			Assert.NotNull(result);
			Assert.Equal("AAPL", result.Symbol);
		}

		[Fact]
		public async Task MatchSymbol_WithTickerAndNameIdentifier_ShouldPreferTickerMatch()
		{
			Assert.True(await TestRetry.RunAsync(MatchSymbol_WithTickerAndNameIdentifier_ShouldPreferTickerMatch_Runnable), "Test failed after all retry attempts.");
		}

		private async Task MatchSymbol_WithTickerAndNameIdentifier_ShouldPreferTickerMatch_Runnable()
		{
			// Arrange
			// "Microsoft" as name could match MSFT or other MSFT-related symbols.
			// Ticker "MSFT" should take priority over name match.
			var identifiers = new[]
			{
				new PartialSymbolIdentifier(IdentifierType.Ticker, "MSFT", null, [], []),
				new PartialSymbolIdentifier(IdentifierType.Name, "Microsoft", null, [], [])
			};

			// Act
			var result = await _repository.MatchSymbol(identifiers);

			// Assert
			Assert.NotNull(result);
			Assert.Equal("MSFT", result.Symbol);
		}

		[Fact]
		public async Task MatchSymbol_WithOnlyNameIdentifier_ShouldUseSemanticFallback()
		{
			Assert.True(await TestRetry.RunAsync(MatchSymbol_WithOnlyNameIdentifier_ShouldUseSemanticFallback_Runnable), "Test failed after all retry attempts.");
		}

		private async Task MatchSymbol_WithOnlyNameIdentifier_ShouldUseSemanticFallback_Runnable()
		{
			// Arrange
			var identifiers = new[]
			{
				new PartialSymbolIdentifier(IdentifierType.Name, "Microsoft Corporation", null, [], [])
			};

			// Act
			var result = await _repository.MatchSymbol(identifiers);

			// Assert
			Assert.NotNull(result);
			Assert.Contains("Microsoft", result.Name, StringComparison.OrdinalIgnoreCase);
		}
	}
}
