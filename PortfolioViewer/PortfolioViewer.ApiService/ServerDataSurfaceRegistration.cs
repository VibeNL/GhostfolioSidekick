using GhostfolioSidekick.PortfolioViewer.ApiService.Services;
using GhostfolioSidekick.PortfolioViewer.WASM.Data.Services;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;

namespace GhostfolioSidekick.PortfolioViewer.ApiService
{
	/// <summary>
	/// Server data-surface registrations extracted from the composition root so their DI lifetimes are
	/// directly testable (see ServerDataSurfaceRegistrationTests): the tax-report cache MUST stay scoped
	/// on the server, and the caching decorators stay scoped next to the singleton IMemoryCache (no
	/// captive dependency).
	/// </summary>
	internal static class ServerDataSurfaceRegistration
	{
		public static IServiceCollection AddServerDataSurface(this IServiceCollection services)
		{
			// Server data surface: reuse the WASM.Data services against the server's SQLite DB (the same DB
			// SyncGrpcService syncs from). The data services read PrimaryCurrency at compute time via
			// IServerConfigurationService, so a missing registration would produce values in the wrong
			// currency. (DI resolution order is independent of registration order — this only needs to be
			// registered, not registered "first".)
			services.AddSingleton<IServerConfigurationService, ServerConfigurationService>();

			// SCOPED on purpose: the tax-report cache spans a whole calendar day and is never invalidated,
			// so a singleton registration would keep /api/data/tax-report serving a day-old result after an
			// import/DB refresh even though CachingAccountDataService's 30s entry expired. Request-scoped
			// instances mean the day-long cache never outlives a request here, so the 30s IMemoryCache
			// decorator is the only freshness bound. (The WASM client keeps the singleton registration —
			// per-app-lifetime caching is acceptable client-side.)
			services.AddScoped<ITaxReportCacheService, TaxReportCacheService>();

			// Mandatory server-side caching for multi-user deployments: many concurrent unsynced clients would
			// otherwise each trigger the heavy EF computations (value history is O(accounts × days), tax report
			// is years × accounts). Short-TTL decorators around the two expensive services; IMemoryCache is a
			// singleton, the decorators are scoped — no captive dependency issue.
			services.AddScoped<AccountDataService>();
			services.AddScoped<IAccountDataService>(serviceProvider =>
				new CachingAccountDataService(serviceProvider.GetRequiredService<AccountDataService>(), serviceProvider.GetRequiredService<IMemoryCache>()));
			services.AddScoped<HoldingsDataService>();
			services.AddScoped<IHoldingsDataService>(serviceProvider =>
				new CachingHoldingsDataService(serviceProvider.GetRequiredService<HoldingsDataService>(), serviceProvider.GetRequiredService<IMemoryCache>()));
			services.AddScoped<IDividendsService, DividendsService>();
			services.AddScoped<ITransactionService, TransactionService>();
			services.AddScoped<IPriceTargetsService, PriceTargetsService>();
			services.AddScoped<IDataIssuesService, DataIssuesService>();

			// IMemoryCache backs the caching decorators registered above (Caching{Account,Holdings}DataService).
			// AddMemoryCache() is the standard registration: it wires MemoryCache's required
			// IOptions<MemoryCacheOptions>/ILoggerFactory dependencies.
			services.AddMemoryCache();
			// CurrencyExchange requires the CONCRETE MemoryCache type (its ClearCache enumerates
			// MemoryCache.Keys, which IMemoryCache does not expose). Expose the SAME singleton instance
			// under the concrete type by casting the IMemoryCache instance, so CurrencyExchange clears
			// exactly the cache the decorators read from (pinned by ResolvingCacheTypes_DoesNotCycle...).
			services.AddSingleton(serviceProvider => (MemoryCache)serviceProvider.GetRequiredService<IMemoryCache>());

			return services;
		}
	}
}