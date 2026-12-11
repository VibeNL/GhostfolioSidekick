using DotLLM.Server;
using GhostfolioSidekick.Configuration;
using GhostfolioSidekick.Database;
using GhostfolioSidekick.Database.Repository;
using GhostfolioSidekick.PortfolioViewer.ApiService.AiServer;
using GhostfolioSidekick.PortfolioViewer.ApiService.Services;
using GhostfolioSidekick.PortfolioViewer.ServiceDefaults;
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
			});
			builder.Services.AddDbContextFactory<DatabaseContext>((serviceProvider, options) =>
			{
				var configHelper = serviceProvider.GetRequiredService<IConfigurationHelper>();
				var connectionString = "Data Source=" + configHelper.GetConnectionStringBackup();
				options.UseSqlite(connectionString);
			}, ServiceLifetime.Scoped);

			// Add currency exchange services for server-side conversion
			builder.Services.AddSingleton<MemoryCache>();
			builder.Services.AddSingleton<IMemoryCache>(x => x.GetRequiredService<MemoryCache>());

			// Register currency services as scoped to avoid singleton dependency issues
			builder.Services.AddScoped<ICurrencyExchange, CurrencyExchange>();

			builder.Services.AddControllers(options =>
			{
				options.SuppressImplicitRequiredAttributeForNonNullableReferenceTypes = true;
				options.SuppressAsyncSuffixInActionNames = false;
			});

			// Server-side LLM inference (dotLLM), always started with the service.
			// Loaded synchronously at startup so API and sidecar share one process; failures are non-fatal.
			var aiServerLoggerFactory = LoggerFactory.Create(logging =>
			{
				logging.AddConfiguration(builder.Configuration.GetSection("Logging"));
				logging.AddConsole();
			});
			var aiServerState = AiServerHost.TryStart(builder.Configuration, aiServerLoggerFactory.CreateLogger("GhostfolioSidekick.PortfolioViewer.ApiService.AiServer"));

			if (aiServerState is not null)
			{
				builder.Services.AddDotLLM(aiServerState);
				builder.Services.AddSingleton<IGgufModelStore, GgufModelStore>();
			}

			var app = builder.Build();

			app.UseCors();

			// Configure the HTTP request pipeline.
			app.UseExceptionHandler();

			// Use HTTPS redirection if needed
			app.UseRouting();
			// Enable gRPC-Web for browser compatibility
			app.UseGrpcWeb(new GrpcWebOptions { DefaultEnabled = true });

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

			// OpenAI-compatible inference endpoints plus model management when the AI server started.
			if (aiServerState is not null)
			{
				// Only the routes this client needs; dotLLM's administrative routes (/v1/models/load, /v1/config, ...) stay unmapped.
				// dotLLM's /health and /ready probes are intentionally unmapped: they would shadow the Aspire health check in development,
				// and model readiness is already exposed by the authenticated GET /v1/models/state endpoint.
				DotLLM.Server.Endpoints.ChatCompletionEndpoint.Map(app);
				DotLLM.Server.Endpoints.ModelEndpoint.Map(app);

				// Inference and model management are resource-heavy (multi-GB downloads, shared model swaps): require the app's access token.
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
