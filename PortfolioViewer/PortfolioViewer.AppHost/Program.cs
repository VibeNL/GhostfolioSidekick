using GhostfolioSidekick.PortfolioViewer.AppHost;

var builder = DistributedApplication.CreateBuilder(args);
builder.WithoutMultithreadedDotnetBuilds(); // Workaround for microsoft/aspire#20709: strip -mt from Aspire-managed builds (WASM task factories)

var blazorapp = builder.AddBlazorWasmApp("blazorapp", "../PortfolioViewer.WASM/PortfolioViewer.WASM.csproj");
var apiService = builder.AddDotnetProject("apiservice", "../PortfolioViewer.ApiService/PortfolioViewer.ApiService.csproj");
builder.AddDotnetProject("blazorServer", "../PortfolioViewer.WASM/PortfolioViewer.WASM.csproj")
						.WithExternalHttpEndpoints()
						.WithBlazorClientApp(blazorapp)
						.WithReference(apiService);

await builder.Build().RunAsync();
