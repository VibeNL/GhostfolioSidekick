using AwesomeAssertions;
using GhostfolioSidekick.PortfolioViewer.WASM.Data.Services;
using Microsoft.Extensions.DependencyInjection;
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
	}
}