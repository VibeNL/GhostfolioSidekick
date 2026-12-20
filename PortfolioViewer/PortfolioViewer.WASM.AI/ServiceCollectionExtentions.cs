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

			// The named client attaches the logged-in access token and never times out on its own: model downloads can take hours, so cancellation is driven by the caller's token.
			// AddHttpMessageHandler (not ConfigurePrimaryHttpMessageHandler): the bearer handler must sit above the platform's fetch-based primary handler; as a primary handler its InnerHandler would stay null and every request throws net_http_handler_not_assigned.
			services.AddHttpClient(ServerInferenceChatClient.ClientName)
				.ConfigureHttpClient(client => client.Timeout = Timeout.InfiniteTimeSpan)
				.AddHttpMessageHandler(sp => new AiServerBearerTokenHandler(sp.GetRequiredService<IJSRuntime>()));

			services.AddSingleton<IAiServerModelSelector, AiServerModelSelector>();

			services.AddSingleton<ServerInferenceChatClient>(s => new ServerInferenceChatClient(
				s.GetRequiredService<IHttpClientFactory>().CreateClient(ServerInferenceChatClient.ClientName),
				s.GetRequiredService<ILogger<ServerInferenceChatClient>>(),
				s.GetRequiredService<IAiModelSelector>(),
				s.GetRequiredService<IAiServerModelSelector>()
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



