using DotLLM.Server;
using Microsoft.Extensions.Configuration;
using System.Diagnostics;

namespace GhostfolioSidekick.PortfolioViewer.ApiService.AiServer;

/// <summary>
/// Hosts a dotLLM inference server inside the API service process so that clients without WebGPU support
/// (mobile browsers, weaker hardware) can run AI chat on the server.
/// The server starts bare: models are downloaded and loaded on demand when a client selects one
/// (<see cref="AiServerModelEndpoints"/>).
/// </summary>
public static class AiServerHost
{
	/// <summary>
	/// Starts the dotLLM inference server in bare mode (no model loaded at boot, no download).
	/// Returns null when startup fails; AI chat is then unavailable.
	/// </summary>
	public static ServerState? TryStart(IConfiguration configuration, ILogger logger)
	{
		try
		{
			var options = configuration.GetSection(AiServerOptions.SectionName).Get<AiServerOptions>() ?? new AiServerOptions();

			logger.LogInformation("Starting dotLLM inference server (device: {Device}); models are downloaded on demand", options.Device);
			var sw = Stopwatch.StartNew();

			// Bare start: no model is loaded at boot (empty Model, like dotLLM's own CLI). Clients select a model and the server downloads it when missing.
			var state = ServerStartup.CreateBareState(new ServerOptions { Model = "", Device = options.Device });

			sw.Stop();
			logger.LogInformation("dotLLM inference server started in {ElapsedMs} ms", (long)sw.ElapsedMilliseconds);
			return state;
		}
		catch (Exception ex)
		{
			logger.LogError(ex, "Failed to start dotLLM inference server");
			return null;
		}
	}
}
