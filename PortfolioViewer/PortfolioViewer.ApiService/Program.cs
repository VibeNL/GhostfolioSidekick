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

			// SyncGrpcService is mapped via MapGrpcService<SyncGrpcService>() below. Grpc.AspNetCore resolves
			// mapped service implementations per call from a per-call request scope, but the lifetime must be
			// explicit: the service takes the SCOPED DatabaseContext, so a scoped registration guarantees one
			// SyncGrpcService (and one DatabaseContext) per concurrent GetEntityData call — the EF DbContext is
			// not thread-safe and must never be shared across concurrent calls.
			builder.Services.AddScoped<SyncGrpcService>();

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

			// Server data surface (WASM.Data services + caching decorators + tax-report cache): extracted so
			// the DI lifetimes are directly testable - the tax-report cache must stay SCOPED on the server.
			builder.Services.AddServerDataSurface();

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
			// Exception: /api/data/database (whole-database transfer) already returns a GZIP-compressed
			// body WITHOUT a Content-Encoding header — the client decompresses explicitly with GZipStream.
			// Re-compressing that incompressible blob would risk browser auto-decompression double-handling
			// and waste CPU, so the transfer path is excluded from this branch.
			app.UseWhen(
				context => context.Request.Path.StartsWithSegments("/api/data", StringComparison.OrdinalIgnoreCase)
					&& !context.Request.Path.StartsWithSegments("/api/data/database", StringComparison.OrdinalIgnoreCase),
				branch => branch.UseResponseCompression());

			// Use HTTPS redirection if needed
			app.UseRouting();
			// Enable gRPC-Web for browser compatibility
			app.UseGrpcWeb(new GrpcWebOptions { DefaultEnabled = true });

			// Server data surface guard: UNCONDITIONAL (independent of whether AI inference is enabled) and
			// ordered before the controllers/static files/fallback, so an unauthenticated /api/data/* request
			// can never fall through to UseStaticFiles/MapFallbackToFile (which would return index.html + 200).
			// Shared extension so the tests exercise this exact code path (see DataApiAuthGuardExtensions).
			app.UseDataApiAuthGuard();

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
