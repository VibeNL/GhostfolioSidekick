using GhostfolioSidekick.AI.Agents;
using GhostfolioSidekick.Database;
using GhostfolioSidekick.Database.Repository;
using GhostfolioSidekick.PortfolioViewer.WASM.AI;
using GhostfolioSidekick.PortfolioViewer.WASM.AI.ServerInference;
using GhostfolioSidekick.PortfolioViewer.WASM.Data.Services;
using GhostfolioSidekick.PortfolioViewer.WASM.Services;
using GhostfolioSidekick.PortfolioViewer.WASM.Services.ServerData;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.WebAssembly.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.JSInterop;

namespace GhostfolioSidekick.PortfolioViewer.WASM;

public class Program
{
	protected Program()
	{
		// Protected constructor to prevent instantiation
	}

	public static async Task Main(string[] args)
	{
		var builder = WebAssemblyHostBuilder.CreateDefault(args);
		builder.RootComponents.Add<App>("#app");
		builder.RootComponents.Add<HeadOutlet>("head::after");

		builder.Services.AddServiceDiscovery();
		builder.Services.ConfigureHttpClientDefaults(static http =>
		{
			http.AddServiceDiscovery();
		});

		// Configure the default HttpClient for all consumers
		// Dev override: set 'DevApiBaseUrl' in appsettings.Development.json or via environment variable
		string? devBaseUrl = builder.Configuration.GetValue<string?>("DevApiBaseUrl");
		Uri apiBaseAddress = !string.IsNullOrEmpty(devBaseUrl) && builder.HostEnvironment.IsDevelopment()
			? new Uri(devBaseUrl)
			: new Uri(builder.HostEnvironment.BaseAddress);

		builder.Services.AddHttpClient(string.Empty, client => client.BaseAddress = apiBaseAddress);

		// The server-inference client sends relative v1/* URIs and must share the default client's origin.
		builder.Services.AddHttpClient(ServerInferenceChatClient.ClientName, client => client.BaseAddress = apiBaseAddress);

		// Server-side data fallback: named client for the /api/data surface, same origin as the default client.
		// The bearer token (localStorage "authToken", written by AuthenticationService) is attached via
		// AddHttpMessageHandler — never ConfigurePrimaryHttpMessageHandler (a DelegatingHandler registered as
		// the primary handler has a null InnerHandler and every request throws). Reuses the AI token handler:
		// same key, same mechanism the token-protected /v1 endpoints use.
		builder.Services.AddHttpClient(ServerDataClient.ClientName, client => client.BaseAddress = apiBaseAddress)
			.AddHttpMessageHandler(sp => new AiServerBearerTokenHandler(sp.GetRequiredService<IJSRuntime>()));

		// Configure custom authentication
		builder.Services.AddAuthorizationCore();
		builder.Services.AddScoped<ITokenValidationService, TokenValidationService>();
		builder.Services.AddScoped<IAuthenticationService, AuthenticationService>();
		builder.Services.AddScoped<AuthenticationStateProvider, CustomAuthenticationStateProvider>();
		builder.Services.AddCascadingAuthenticationState();

		builder.Services.AddSingleton<SqlitePersistence>();

		builder.Services.AddBesqlDbContextFactory<DatabaseContext>((sp, options) =>
		{
			options.UseSqlite($"Data Source={DatabaseContext.DbFileName}");
			options.UseLazyLoadingProxies();
		});

		builder.Services.AddWebChatClient();
		builder.Services.AddAgents();
		builder.Services.AddPortfolioTools();

		// Register ServerConfigurationService for DI
		builder.Services.AddSingleton<IServerConfigurationService, ServerConfigurationService>();

		// Register PortfolioClient for DI
		builder.Services.AddScoped<Clients.PortfolioClient>();

		// Seam so the singleton SyncOrchestrator can resolve the scoped PortfolioClient per sync run (and tests can mock it).
		builder.Services.AddScoped<Clients.ISyncClient>(sp => sp.GetRequiredService<Clients.PortfolioClient>());

		// One-request database-snapshot transfer (fast mobile sync path) over the /api/data surface:
		// the named "server-data" client (BaseAddress + bearer token via AddHttpMessageHandler), the
		// same plumbing as the other server-data calls. Scoped: the swap is validated through the
		// scoped IDbContextFactory<DatabaseContext>.
		builder.Services.AddScoped<IDatabaseTransferService>(sp => new DatabaseTransferService(
			sp.GetRequiredService<IHttpClientFactory>().CreateClient(ServerDataClient.ClientName),
			sp.GetRequiredService<IDbContextFactory<DatabaseContext>>(),
			sp.GetRequiredService<SqlitePersistence>(),
			sp.GetRequiredService<ILogger<DatabaseTransferService>>()));

		// Register SyncTrackingService for DI. Singleton: stateless JS-interop wrapper, and the
		// singleton SyncOrchestrator/SyncStateService consume it (scoped would be a captive dependency).
		builder.Services.AddSingleton<ISyncTrackingService, SyncTrackingService>();

		// Register WakeLockService for DI (singleton for the same reason as ISyncTrackingService).
		builder.Services.AddSingleton<IWakeLockService, WakeLockService>();

		// Validates the persisted last-sync marker against the actual local database at startup
		// (marker/DB are persisted separately and can desync). Singleton-safe: IDbContextFactory is safe.
		builder.Services.AddSingleton<ILocalDataReadinessProbe, LocalDataReadinessProbe>();

		// Global sync state machine + orchestrator (singletons so every page/layout shares one sync state)
		builder.Services.AddSingleton<SyncStateService>();
		builder.Services.AddSingleton<SyncOrchestrator>();

		// Single implementation of the readiness-transition → app-reload invariant, shared by
		// DataReadinessGuard (gated pages) and Home's ungated sync path.
		builder.Services.AddSingleton<ScopeTransitionReloader>();

		// Register VersionService for DI
		builder.Services.AddScoped<IVersionService, VersionService>();

		builder.Services.AddSingleton<ITestContextService, TestContextService>();
		builder.Services.AddSingleton<IPrivacyModeService, PrivacyModeService>();

		builder.Logging.SetMinimumLevel(LogLevel.Trace);

		// Performance Calculations
		builder.Services.AddSingleton<MemoryCache, MemoryCache>();
		builder.Services.AddSingleton<IMemoryCache>(x => x.GetRequiredService<MemoryCache>());

		builder.Services.AddSingleton<ICurrencyExchange, CurrencyExchange>();

		// Local (synced database) implementations stay registered as concrete types; the interface
		// registrations below are scope-aware decorators that pick Local or Server ONCE per scope
		// (IDataScopeSelector), so a single render never mixes local and server rows.
		builder.Services.AddScoped<HoldingsDataService>();
		builder.Services.AddScoped<AccountDataService>();
		builder.Services.AddScoped<TransactionService>();
		// Singleton on the client is intentional: the tax report may stay cached for the app lifetime
		// (one calendar day). The server registers it SCOPED instead — see ApiService Program.cs — so its
		// 30s caching decorator bounds freshness after imports/DB refreshes.
		builder.Services.AddSingleton<ITaxReportCacheService, TaxReportCacheService>();

		// Data Issues Service
		builder.Services.AddScoped<DataIssuesService>();
		builder.Services.AddScoped<ICsvExportService, CsvExportService>();

		// Holding Identifier Mapping Service
		builder.Services.AddScoped<IHoldingIdentifierMappingService, HoldingIdentifierMappingService>();

		// Register DividendsService for DI
		builder.Services.AddScoped<DividendsService>();

		// Register PriceTargetsService for DI
		builder.Services.AddScoped<PriceTargetsService>();

		// Server-side data fallback: sticky scope selector + health probe + HTTP server-data clients.
		builder.Services.AddScoped<IDataScopeSelector, DataScopeSelector>();
		builder.Services.AddScoped<IServerDataAvailabilityProbe, ServerDataAvailabilityProbe>();

		builder.Services.AddScoped(sp => new ServerAccountDataService(sp.GetRequiredService<IHttpClientFactory>().CreateClient(ServerDataClient.ClientName)));
		builder.Services.AddScoped(sp => new ServerHoldingsDataService(sp.GetRequiredService<IHttpClientFactory>().CreateClient(ServerDataClient.ClientName)));
		builder.Services.AddScoped(sp => new ServerDividendsService(sp.GetRequiredService<IHttpClientFactory>().CreateClient(ServerDataClient.ClientName)));
		builder.Services.AddScoped(sp => new ServerTransactionService(sp.GetRequiredService<IHttpClientFactory>().CreateClient(ServerDataClient.ClientName)));
		builder.Services.AddScoped(sp => new ServerPriceTargetsService(sp.GetRequiredService<IHttpClientFactory>().CreateClient(ServerDataClient.ClientName)));
		builder.Services.AddScoped(sp => new ServerDataIssuesService(sp.GetRequiredService<IHttpClientFactory>().CreateClient(ServerDataClient.ClientName)));

		// Interface registrations = decorators: pages inject the interfaces and transparently get
		// server-fallback data when local sync has not run (LocalDataReady ? Local : Server, decided once).
		builder.Services.AddScoped<IAccountDataService>(sp => new AccountDataServiceFallback(
			sp.GetRequiredService<IDataScopeSelector>(),
			sp.GetRequiredService<AccountDataService>(),
			sp.GetRequiredService<ServerAccountDataService>()));
		builder.Services.AddScoped<IHoldingsDataService>(sp => new HoldingsDataServiceFallback(
			sp.GetRequiredService<IDataScopeSelector>(),
			sp.GetRequiredService<HoldingsDataService>(),
			sp.GetRequiredService<ServerHoldingsDataService>()));
		builder.Services.AddScoped<IDividendsService>(sp => new DividendsServiceFallback(
			sp.GetRequiredService<IDataScopeSelector>(),
			sp.GetRequiredService<DividendsService>(),
			sp.GetRequiredService<ServerDividendsService>()));
		builder.Services.AddScoped<ITransactionService>(sp => new TransactionServiceFallback(
			sp.GetRequiredService<IDataScopeSelector>(),
			sp.GetRequiredService<TransactionService>(),
			sp.GetRequiredService<ServerTransactionService>()));
		builder.Services.AddScoped<IPriceTargetsService>(sp => new PriceTargetsServiceFallback(
			sp.GetRequiredService<IDataScopeSelector>(),
			sp.GetRequiredService<PriceTargetsService>(),
			sp.GetRequiredService<ServerPriceTargetsService>()));
		builder.Services.AddScoped<IDataIssuesService>(sp => new DataIssuesServiceFallback(
			sp.GetRequiredService<IDataScopeSelector>(),
			sp.GetRequiredService<DataIssuesService>(),
			sp.GetRequiredService<ServerDataIssuesService>()));

		var app = builder.Build();

		// Initialize the database after building the app
		var serviceScope = app.Services.CreateScope();
		var sqlitePersistence = serviceScope.ServiceProvider.GetRequiredService<SqlitePersistence>();
		await sqlitePersistence.InitializeDatabase();

		// Bring the local database schema up to date BEFORE the first render. The DB file can be
		// restored from IndexedDB in a state that predates the current build (e.g. after an app
		// update added tables, or a persistence write that never completed); gated pages query it
		// immediately once the last-sync marker says local data is ready, and a missing table would
		// fail every page with "no such table". Best effort: a failure here must not block app
		// start — sync re-runs migrations and recreates the database on failure.
		try
		{
			var dbContextFactory = serviceScope.ServiceProvider.GetRequiredService<IDbContextFactory<DatabaseContext>>();
			await using var startupContext = await dbContextFactory.CreateDbContextAsync();
			await startupContext.Database.MigrateAsync();
		}
		catch (Exception ex)
		{
			Console.WriteLine($"Startup migration check failed: {ex.Message}");
		}

		// Preload server configuration to avoid blocking calls later
		try
		{
			var serverConfigService = app.Services.GetRequiredService<IServerConfigurationService>();
			await serverConfigService.GetPrimaryCurrencyAsync();
		}
		catch (Exception)
		{
			// Ignore errors during preload - the service will fall back to defaults
		}

		// Initialize the global sync state from the persisted last-sync marker (best effort) so
		// gated pages know whether local data is ready before the first render.
		try
		{
			await app.Services.GetRequiredService<SyncStateService>().InitializeAsync();
		}
		catch (Exception)
		{
			// Ignore: LocalDataReady stays false and the user can sync from Home.
		}

		await app.RunAsync();
	}
}
