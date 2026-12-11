using GhostfolioSidekick.PortfolioViewer.AppHost;

var builder = DistributedApplication.CreateBuilder(args);
builder.WithoutMultithreadedDotnetBuilds(); // Workaround for microsoft/aspire#20709: strip -mt from Aspire-managed builds (WASM task factories)

// The API service also serves the WASM client (staged into its wwwroot by an MSBuild target in PortfolioViewer.ApiService.csproj), so one same-origin endpoint hosts the whole app — no separate Blazor server resource needed.
var apiService = builder.AddDotnetProject("apiservice", "../PortfolioViewer.ApiService/PortfolioViewer.ApiService.csproj")
						.WithExternalHttpEndpoints();

await builder.Build().RunAsync();
