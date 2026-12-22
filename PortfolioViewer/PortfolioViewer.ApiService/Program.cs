using GhostfolioSidekick.Configuration;
using GhostfolioSidekick.Database;
using GhostfolioSidekick.Database.Repository;
using GhostfolioSidekick.PortfolioViewer.ApiService.AiServer;
using GhostfolioSidekick.PortfolioViewer.ApiService.Auth;
using GhostfolioSidekick.PortfolioViewer.ApiService.Services;
using GhostfolioSidekick.PortfolioViewer.ServiceDefaults;
using GhostfolioSidekick.PortfolioViewer.WASM.Data.Services;
using Microsoft.AspNetCore.ResponseCompression;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging;
using Scalar.AspNetCore;
using System.Diagnostics.CodeAnalysis;

namespace GhostfolioSidekick.PortfolioViewer.ApiService
{
	[ExcludeFromCodeCoverage]
	public class Program
	{
		protected Program()
		{
			// Protected constructor to prevent instantiation
		}

		public static async Task Main(string[] args)
		{
			var app = BuildApp(args);
			await app.RunAsync();
		}

		public static WebApplication BuildApp(string[] args)
		{
			var builder = WebApplication.CreateBuilder(args);

			// Add service defaults & Aspire client integrations.
			builder.AddServiceDefaults();

			// Service defaults no longer attach the standard resilience handler globally: register it for the generic proxy client (ProxyController), which benefits from transient-fault retries. The AI inference proxy below deliberately runs without it — streaming completions run for minutes with an infinite timeout, and Polly retries there would only delay failure detection when the server is down.
			// string.Empty targets the unnamed default client that ProxyController resolves via CreateClient().
			builder.Services.AddHttpClient(string.Empty).AddStandardResilienceHandler();

			// Add services to the container.
			builder.Services.AddProblemDetails();

			// Learn more about configuring OpenAPI at https://aka.ms/aspnet/openapi
			builder.Services.AddOpenApi();

			// Add gRPC services
			builder.Services.AddGrpc();

			// Register configuration helper
			builder.Services.AddSingleton<IApplicationSettings, ApplicationSettings>();
			builder.Services.AddSingleton<IConfigurationHelper, ConfigurationHelper>();

			builder.Services.AddCors(options =>
			{
				options.AddDefaultPolicy(policy =>
				{
						// Closed by default: same-origin deployments (ContainerHost, Aspire dev) need no CORS at all.
						// Set Cors:AllowedOrigins only for split-domain deployments that serve the UI from a different origin than the API.
					var allowedOrigins = builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? [];
					if (allowedOrigins.Length > 0)
					{
						policy.WithOrigins(allowedOrigins);
					}

					policy.AllowAnyMethod()
						   .AllowAnyHeader()
						   .WithExposedHeaders("Grpc-Status", "Grpc-Message", "Grpc-Encoding", "Grpc-Accept-Encoding");
				});
			});

			// Configure SQLite connection using configuration helper
			builder.Services.AddDbContext<DatabaseContext>((serviceProvider, options) =>
			{
				var configHelper = serviceProvider.GetRequiredService<IConfigurationHelper>();
				var connectionString = "Data Source=" + configHelper.GetConnectionStringBackup();
				options.UseSqlite(connectionString);

				// The shared WASM.Data services rely on lazy-loaded navigations (e.g. Holding.SymbolProfiles
				// inside GetHoldingsInternallyAsync); without proxies those navigations stay empty and the
				// data surface would silently return empty results. Mirrors the WASM app's registration.
				options.UseLazyLoadingProxies();
			});
			builder.Services.AddDbContextFactory<DatabaseContext>((serviceProvider, options) =>
			{
				var configHelper = serviceProvider.GetRequiredService<IConfigurationHelper>();
				var connectionString = "Data Source=" + configHelper.GetConnectionStringBackup();
				options.UseSqlite(connectionString);
				options.UseLazyLoadingProxies();
			}, ServiceLifetime.Scoped);

			// Server data surface: reuse the WASM.Data services against the server's SQLite DB (the same DB
			// SyncGrpcService syncs from). IServerConfigurationService MUST be registered before any data
			// service resolves — the services read PrimaryCurrency at compute time, so a missing/wrong
			// registration would produce values in the wrong currency.
			builder.Services.AddSingleton<IServerConfigurationService, ServerConfigurationService>();
			builder.Services.AddSingleton<ITaxReportCacheService, TaxReportCacheService>();

			// Mandatory server-side caching for multi-user deployments: many concurrent unsynced clients would
			// otherwise each trigger the heavy EF computations (value history is O(accounts × days), tax report
			// is years × accounts). Short-TTL decorators around the two expensive services; IMemoryCache is a
			// singleton, the decorators are scoped — no captive-dependency issue.
			builder.Services.AddScoped<AccountDataService>();
			builder.Services.AddScoped<IAccountDataService>(serviceProvider =>
				new CachingAccountDataService(serviceProvider.GetRequiredService<AccountDataService>(), serviceProvider.GetRequiredService<IMemoryCache>()));
			builder.Services.AddScoped<HoldingsDataService>();
			builder.Services.AddScoped<IHoldingsDataService>(serviceProvider =>
				new CachingHoldingsDataService(serviceProvider.GetRequiredService<HoldingsDataService>(), serviceProvider.GetRequiredService<IMemoryCache>()));
			builder.Services.AddScoped<IDividendsService, DividendsService>();
			builder.Services.AddScoped<ITransactionService, TransactionService>();
			builder.Services.AddScoped<IPriceTargetsService, PriceTargetsService>();
			builder.Services.AddScoped<IDataIssuesService, DataIssuesService>();

			// IMemoryCache backs the caching decorators registered above (Caching{Account,Holdings}DataService).
			// AddMemoryCache() is the standard registration: it wires MemoryCache's required
			// IOptions<MemoryCacheOptions>/ILoggerFactory dependencies (MemoryCache has no parameterless
			// constructor, so a bare AddSingleton<MemoryCache>() cannot be constructed by DI).
			builder.Services.AddMemoryCache();
			// CurrencyExchange requires the CONCRETE MemoryCache type (its ClearCache enumerates
			// MemoryCache.Keys, which IMemoryCache does not expose); AddMemoryCache() registers only the
			// IMemoryCache interface, so expose the same singleton instance under the concrete type as well.
			builder.Services.AddSingleton(sp => (MemoryCache)sp.GetRequiredService<IMemoryCache>());

			// Register currency services as scoped to avoid singleton dependency issues
			builder.Services.AddScoped<ICurrencyExchange, CurrencyExchange>();

			// Response compression: the server data surface (/api/data/*) serves large daily/time-series
			// payloads to mobile clients over cellular — uncompressed they are a regression risk.
			builder.Services.AddResponseCompression(options =>
			{
				options.EnableForHttps = true;
				options.Providers.Add<BrotliCompressionProvider>();
				options.Providers.Add<GzipCompressionProvider>();
			});

			builder.Services.AddControllers(options =>
			{
				options.SuppressImplicitRequiredAttributeForNonNullableReferenceTypes = true;
				options.SuppressAsyncSuffixInActionNames = false;
			});

			// Server-side LLM inference via an external OpenAI-compatible server (Ollama, llama.cpp's llama-server, ...), proxied under /v1.
			var aiServerOptions = builder.Configuration.GetSection(AiServerOptions.SectionName).Get<AiServerOptions>() ?? new AiServerOptions();
			var aiServerEnabled = false;
			if (!string.IsNullOrWhiteSpace(aiServerOptions.BaseUrl))
			{
				var baseAddressText = aiServerOptions.BaseUrl.EndsWith('/') ? aiServerOptions.BaseUrl : aiServerOptions.BaseUrl + "/";
				if (Uri.TryCreate(baseAddressText, UriKind.Absolute, out var serverBaseAddress))
				{
					builder.Services.AddHttpClient(AiServerProxy.ClientName, client =>
					{
						client.BaseAddress = serverBaseAddress;

						// Streaming completions can run for minutes, so this client has no timeout; the short model-state probes bound themselves separately (see AiServerProxy.TryGetLoadedModelAsync).
						client.Timeout = Timeout.InfiniteTimeSpan;
					});

					aiServerEnabled = true;
				}
				else
				{
					LoggerFactory.Create(logging => logging.AddConsole())
						.CreateLogger("GhostfolioSidekick.PortfolioViewer.ApiService.AiServer")
						.LogError("AiServer:BaseUrl '{BaseUrl}' is not a valid absolute URL; server-side inference is disabled", aiServerOptions.BaseUrl);
				}
			}

			var app = builder.Build();

			app.UseCors();

			// Configure the HTTP request pipeline.
			app.UseExceptionHandler();

			// Compress only the server data API (/api/data/*). The UseWhen branch leaves the rest of the
			// pipeline untouched, so the SPA fallback ordering at the end is unaffected.
			app.UseWhen(
				context => context.Request.Path.StartsWithSegments("/api/data", StringComparison.OrdinalIgnoreCase),
				branch => branch.UseResponseCompression());

			// Use HTTPS redirection if needed
			app.UseRouting();
			// Enable gRPC-Web for browser compatibility
			app.UseGrpcWeb(new GrpcWebOptions { DefaultEnabled = true });

			// Server data surface guard: UNCONDITIONAL (independent of whether AI inference is enabled) and
			// ordered before the controllers/static files/fallback, so an unauthenticated /api/data/* request
			// can never fall through to UseStaticFiles/MapFallbackToFile (which would return index.html + 200).
			// Deliberately NOT AiServerAuth: its /v1 predicate + the AI-disabled 503 branch would wrongly
			// reject /api/data when inference is unconfigured.
			var dataApiSettings = app.Services.GetRequiredService<IApplicationSettings>();
			app.Use(async (context, next) =>
			{
				if (DataApiAuth.Protects(context.Request) && !DataApiAuth.IsAuthorized(context.Request, dataApiSettings.GhostfolioAccessToken))
				{
					context.Response.StatusCode = StatusCodes.Status401Unauthorized;
					return;
				}

				await next();
			});

			if (app.Environment.IsDevelopment())
			{
				app.MapOpenApi();
				app.MapScalarApiReference(options =>
				{
					options.WithDefaultHttpClient(ScalarTarget.CSharp, ScalarClient.HttpClient);
				}
				);
			}
			// Map gRPC services
			app.MapGrpcService<SyncGrpcService>().EnableGrpcWeb();
			// Map API controllers BEFORE fallback routes
			app.MapControllers();

			// OpenAI-compatible inference endpoints plus model management, proxied to the external server when configured.
			if (aiServerEnabled)
			{
				app.MapAiServerChatProxy();

				// Inference is resource-heavy on the upstream server: require the app's access token.
				var settings = app.Services.GetRequiredService<IApplicationSettings>();
				app.Use(async (context, next) =>
				{
					if (AiServerAuth.Protects(context.Request) && !AiServerAuth.IsAuthorized(context.Request, settings.GhostfolioAccessToken))
					{
						context.Response.StatusCode = StatusCodes.Status401Unauthorized;
						return;
					}

					await next();
				});

				app.MapAiServerModelEndpoints();
			}
			else
			{
				// Server-side inference is not configured: answer /v1 explicitly instead of letting the SPA fallback return HTML with 200.
				app.Use(async (context, next) =>
				{
					// Reuse the auth guard's predicate so the protected surface stays defined in one place; case-insensitive like route matching.
					if (!AiServerAuth.Protects(context.Request))
					{
						await next();
						return;
					}

					context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
					await context.Response.WriteAsJsonAsync(new { error = "Server-side AI inference is not configured (set AiServer:BaseUrl)." });
				});
			}

			app.MapDefaultEndpoints();

			// Static files and fallback should come last
			app.UseStaticFiles(new StaticFileOptions
			{
				FileProvider = new PhysicalFileProvider(Path.Combine(Directory.GetCurrentDirectory(), "wwwroot")),
				ServeUnknownFileTypes = true, // Allow serving files with unknown MIME types
				DefaultContentType = "application/octet-stream" // Default MIME type for unknown files
			});
			app.MapFallbackToFile("index.html");

			return app;
		}
	}
}
