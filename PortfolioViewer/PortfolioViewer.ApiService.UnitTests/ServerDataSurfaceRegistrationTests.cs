using AwesomeAssertions;
using GhostfolioSidekick.Database;
using GhostfolioSidekick.Database.Repository;
using GhostfolioSidekick.PortfolioViewer.WASM.Data.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit.v3;

namespace GhostfolioSidekick.PortfolioViewer.ApiService.UnitTests
{
	/// <summary>
	/// Pins the server data-surface DI lifetimes extracted from Program.cs into
	/// ServerDataSurfaceRegistration. The tax-report cache MUST stay scoped on the server: a singleton
	/// registration would outlive a request and keep serving a day-old report after an import/DB refresh
	/// (the CachingAccountDataService 30s decorator would no longer bound freshness). These assertions
	/// fail the moment the registration lifetime regresses.
	/// </summary>
	public class ServerDataSurfaceRegistrationTests
	{
		[Fact]
		public void TaxReportCacheService_IsRegisteredScoped()
		{
			var services = new ServiceCollection();
			services.AddServerDataSurface();

			var descriptor = Assert.Single(services, d => d.ServiceType == typeof(ITaxReportCacheService));
			descriptor.Lifetime.Should().Be(ServiceLifetime.Scoped,
				"a singleton tax cache would outlive the request and serve a day-old report after an import/DB refresh");
		}

		[Fact]
		public void CachingDecorators_AreRegisteredScoped()
		{
			var services = new ServiceCollection();
			services.AddServerDataSurface();

			var accountDecorator = Assert.Single(services, d => d.ServiceType == typeof(IAccountDataService));
			accountDecorator.Lifetime.Should().Be(ServiceLifetime.Scoped);

			var holdingsDecorator = Assert.Single(services, d => d.ServiceType == typeof(IHoldingsDataService));
			holdingsDecorator.Lifetime.Should().Be(ServiceLifetime.Scoped);
		}

		[Fact]
		public void ResolvingCacheTypes_DoesNotCycle_AndSharesOneMemoryCacheInstance()
		{
			// Descriptor inspection alone cannot catch a DI resolution cycle (last-wins descriptors that
			// resolve each other recurse at resolve time, not registration time). Build a real provider and
			// resolve the concrete MemoryCache, the IMemoryCache interface, and CurrencyExchange (which needs
			// the concrete type) — a cycle would StackOverflow here.
			var services = new ServiceCollection();
			services.AddServerDataSurface();
			services.AddLogging();
			services.AddSingleton<ICurrencyExchange, CurrencyExchange>();
			// Of CurrencyExchange's dependencies, only the DB factory needs mocking; MemoryCache and
			// logging come from the registrations above. This proves the concrete MemoryCache resolves
			// without a DI cycle.
			services.AddSingleton(new Mock<IDbContextFactory<DatabaseContext>>().Object);

			using var provider = services.BuildServiceProvider();
			using var scope = provider.CreateScope();

			var concrete = scope.ServiceProvider.GetRequiredService<MemoryCache>();
			var viaInterface = scope.ServiceProvider.GetRequiredService<IMemoryCache>();
			var currencyExchange = scope.ServiceProvider.GetRequiredService<ICurrencyExchange>();

			concrete.Should().NotBeNull();
			viaInterface.Should().NotBeNull();
			currencyExchange.Should().NotBeNull();

			// The concrete type and the interface must be the SAME singleton instance, so CurrencyExchange's
			// ClearCache (which enumerates MemoryCache.Keys) clears exactly the cache the decorators read from.
			viaInterface.Should().BeSameAs(concrete,
				"a separate instance would let CurrencyExchange clear a cache the decorators never read");
		}
	}
}