using GhostfolioSidekick.AI.Common;
using GhostfolioSidekick.PortfolioViewer.WASM.AI.AiInference;
using GhostfolioSidekick.PortfolioViewer.WASM.AI.Portfolio;
using GhostfolioSidekick.PortfolioViewer.WASM.AI.ServerInference;
using GhostfolioSidekick.PortfolioViewer.WASM.AI.WebLLM;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;

namespace GhostfolioSidekick.PortfolioViewer.WASM.AI
{
	public static class ServiceCollectionExtentions
	{
		public static void AddWebChatClient(this IServiceCollection services)
		{
			services.AddSingleton<IAiModelSelector>(s => new AiModelSelector(s.GetRequiredService<IJSRuntime>()));

			services.AddSingleton<WebLLMChatClient>((s) => new WebLLMChatClient(
				s.GetRequiredService<IJSRuntime>(),
				s.GetRequiredService<ILogger<WebLLMChatClient>>(),
				s.GetRequiredService<IAiModelSelector>()
			));

			services.AddSingleton<ServerInferenceChatClient>(s => new ServerInferenceChatClient(
				s.GetRequiredService<IHttpClientFactory>().CreateClient(string.Empty),
				s.GetRequiredService<ILogger<ServerInferenceChatClient>>(),
				s.GetRequiredService<IAiModelSelector>()
			));

			services.AddSingleton<IAiInferenceModeSelector>(s => new AiInferenceModeSelector(
				s.GetRequiredService<IJSRuntime>(),
				s.GetRequiredService<ILogger<AiInferenceModeSelector>>()
			));

			// The router picks the backend from the user's selection; both backends are always linked.
			services.AddSingleton<ICustomChatClient>((s) => new ChatClientRouter(
				s.GetRequiredService<IAiInferenceModeSelector>(),
				s.GetRequiredService<WebLLMChatClient>(),
				s.GetRequiredService<ServerInferenceChatClient>()
			));

			// Forward IChatClient to the ICustomChatClient registration so that
			// components depending on the base interface (e.g. ResearchAgentToolProvider) resolve correctly.
			services.AddSingleton<IChatClient>(s => s.GetRequiredService<ICustomChatClient>());

			services.AddSingleton(s => new ModelInfo
			{
				Name = AiModelCatalog.DefaultId,
				MaxTokens = 4096
			});
		}

		public static void AddPortfolioTools(this IServiceCollection services)
		{
			services.AddSingleton<IAgentToolProvider, PortfolioAgentToolProvider>();
		}
	}
}



