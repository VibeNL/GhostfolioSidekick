using AwesomeAssertions;
using GhostfolioSidekick.Model;
using GhostfolioSidekick.PortfolioViewer.WASM.Data.Models;
using GhostfolioSidekick.PortfolioViewer.WASM.Data.Services;
using Xunit;

namespace PortfolioViewer.WASM.Data.UnitTests.Services
{
	/// <summary>
	/// Pins the tax-report cache semantics. The API server registers this service SCOPED (ApiService
	/// Program.cs) so the day-long validity never outlives a request — freshness there is bounded by the
	/// 30s CachingAccountDataService decorator. These tests pin the per-instance isolation that the scoped
	/// registration relies on, plus the store/invalidate behavior. The WASM client keeps the singleton
	/// registration (per-app-lifetime caching is acceptable client-side).
	/// </summary>
	public class TaxReportCacheServiceTests
	{
		private static TaxReportRow Row() => new()
		{
			Year = 2026,
			AccountId = 1,
			AccountName = "Broker",
			AssetValue = Money.Zero(Currency.EUR),
			CashBalance = Money.Zero(Currency.EUR),
			TotalValue = Money.Zero(Currency.EUR),
		};

		[Fact]
		public void Store_MakesCacheValid_ForCurrentDay()
		{
			var cut = new TaxReportCacheService();
			cut.IsValid.Should().BeFalse("a fresh instance holds no cached result");

			var result = new List<TaxReportRow> { Row() };
			cut.Store(result);

			cut.IsValid.Should().BeTrue();
			cut.CachedAt.Should().Be(DateOnly.FromDateTime(DateTime.Today));
			cut.CachedResult.Should().BeSameAs(result);
		}

		[Fact]
		public void Invalidate_ClearsValidity()
		{
			var cut = new TaxReportCacheService();
			cut.Store([Row()]);

			cut.Invalidate();

			cut.IsValid.Should().BeFalse();
			cut.CachedResult.Should().BeNull();
		}

		[Fact]
		public void SeparateInstances_DoNotShareState()
		{
			// The server registers the cache SCOPED: two scopes must not see each other's entries, so a
			// day-old result can never leak across requests (freshness is then bounded by the 30s
			// CachingAccountDataService decorator's IMemoryCache entry).
			var scopeOne = new TaxReportCacheService();
			var scopeTwo = new TaxReportCacheService();
			scopeOne.Store([Row()]);

			scopeOne.IsValid.Should().BeTrue();
			scopeTwo.IsValid.Should().BeFalse();
			scopeTwo.CachedResult.Should().BeNull();
		}
	}
}