using AwesomeAssertions;
using GhostfolioSidekick.Model;
using GhostfolioSidekick.PortfolioViewer.WASM.Data.Models;
using GhostfolioSidekick.PortfolioViewer.WASM.Data.Services;
using Xunit;

namespace PortfolioViewer.WASM.Data.UnitTests.Services
{
	/// <summary>
	/// Pins the tax-report cache store/invalidate behavior. The API server registers this service SCOPED
	/// (ApiService Program.cs) so the day-long validity never outlives a request — freshness there is
	/// bounded by the 30s CachingAccountDataService decorator; the scoped-registration guarantee is pinned
	/// by ServerDataSurfaceRegistrationTests.TaxReportCacheService_IsRegisteredScoped. The WASM client
	/// keeps the singleton registration (per-app-lifetime caching is acceptable client-side).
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
		public void IsValid_IsFalse_WhenCachedOnAPreviousDay()
		{
			// The cache is only valid for the current calendar day. A regression that dropped the date
			// check would serve a day-old tax report forever — the exact problem the scoped server
			// registration exists to bound. Pin the day-boundary explicitly via the test seam.
			var cut = new TaxReportCacheService();
			cut.StoreAsOf([Row()], DateOnly.FromDateTime(DateTime.Today).AddDays(-1));

			cut.IsValid.Should().BeFalse("a result cached yesterday must not be served today");
		}

		[Fact]
		public void IsValid_IsTrue_WhenCachedOnTheCurrentDay()
		{
			var cut = new TaxReportCacheService();
			cut.StoreAsOf([Row()], DateOnly.FromDateTime(DateTime.Today));

			cut.IsValid.Should().BeTrue();
		}
	}
}