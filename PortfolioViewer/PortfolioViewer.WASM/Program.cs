using GhostfolioSidekick.AI.Agents;
using GhostfolioSidekick.Database;
using GhostfolioSidekick.Database.Repository;
using GhostfolioSidekick.PortfolioViewer.WASM.AI;
using GhostfolioSidekick.PortfolioViewer.WASM.AI.ServerInference;
using GhostfolioSidekick.PortfolioViewer.WASM.Data.Services;
using GhostfolioSidekick.PortfolioViewer.WASM.Services;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.WebAssembly.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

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

		// Register SyncTrackingService for DI. Singleton: stateless JS-interop wrapper, and the
		// singleton SyncOrchestrator/SyncStateService consume it (scoped would be a captive dependency).
		builder.Services.AddSingleton<ISyncTrackingService, SyncTrackingService>();

		// Register WakeLockService for DI (singleton for the same reason as ISyncTrackingService).
		builder.Services.AddSingleton<IWakeLockService, WakeLockService>();

		// Global sync state machine + orchestrator (singletons so every page/layout shares one sync state)
		builder.Services.AddSingleton<SyncStateService>();
		builder.Services.AddSingleton<SyncOrchestrator>();

		// Register VersionService for DI
		builder.Services.AddScoped<IVersionService, VersionService>();

		builder.Services.AddSingleton<ITestContextService, TestContextService>();
		builder.Services.AddSingleton<IPrivacyModeService, PrivacyModeService>();

		builder.Logging.SetMinimumLevel(LogLevel.Trace);

		// Performance Calculations
		builder.Services.AddSingleton<MemoryCache, MemoryCache>();
		builder.Services.AddSingleton<IMemoryCache>(x => x.GetRequiredService<MemoryCache>());

		builder.Services.AddSingleton<ICurrencyExchange, CurrencyExchange>();
		builder.Services.AddScoped<IHoldingsDataService, HoldingsDataService>();
		builder.Services.AddScoped<IAccountDataService, AccountDataService>();
		builder.Services.AddScoped<ITransactionService, TransactionService>();
		builder.Services.AddSingleton<ITaxReportCacheService, TaxReportCacheService>();

		// Data Issues Service
		builder.Services.AddScoped<IDataIssuesService, DataIssuesService>();
		builder.Services.AddScoped<ICsvExportService, CsvExportService>();

		// Holding Identifier Mapping Service
		builder.Services.AddScoped<IHoldingIdentifierMappingService, HoldingIdentifierMappingService>();

		// Register DividendsService for DI
		builder.Services.AddScoped<IDividendsService, DividendsService>();

		// Register PriceTargetsService for DI
		builder.Services.AddScoped<IPriceTargetsService, PriceTargetsService>();

		var app = builder.Build();

		// Initialize the database after building the app
		var serviceScope = app.Services.CreateScope();
		var sqlitePersistence = serviceScope.ServiceProvider.GetRequiredService<SqlitePersistence>();
		await sqlitePersistence.InitializeDatabase();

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
