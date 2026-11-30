using GhostfolioSidekick.AI.Common;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using System.Diagnostics.CodeAnalysis;

namespace GhostfolioSidekick.AI.Agents
{
	[ExcludeFromCodeCoverage]
	public class AgentOrchestrator
	{
		private ChatClientAgent mainAgent;
		private DateOnly agentDate = DateOnly.FromDateTime(DateTime.UtcNow);
		private readonly List<AITool> allTools;
		private readonly AgentLogger logger;
		private readonly ICustomChatClient chatClient;
		private AgentSession? session;

		public AgentOrchestrator(IServiceProvider serviceProvider, AgentLogger logger)
		{
			chatClient = serviceProvider.GetRequiredService<ICustomChatClient>();

			var toolProviders = (serviceProvider.GetService(typeof(IEnumerable<IAgentToolProvider>)) as IEnumerable<IAgentToolProvider>)
				?.ToList() ?? [];
			allTools = [];

			foreach (var provider in toolProviders)
			{
				allTools.AddRange(provider.GetTools());
			}

			mainAgent = GhostfolioSidekick.Create(chatClient, allTools);

			this.logger = logger;
		}

		public IReadOnlyCollection<ChatMessage> History()
		{
			if (session == null)
			{
				return [];
			}

			FixupMemory();

			if (session.TryGetInMemoryChatHistory(out var chatHistory))
			{
				return chatHistory.Where(x => x.Text != null).ToList();
			}

			return [];
		}

		private void FixupMemory()
		{
			if (session == null)
			{
				return;
			}

			List<ChatMessage> cleanedChatHistory = [];
			if (session.TryGetInMemoryChatHistory(out var chatHistory))
			{
				// Add toolcall names as additional properties to the next message from the agent, so that they can be displayed in the UI.
				List<string> toolsCalls = [];
				foreach (var message in chatHistory)
				{
					var calls = message.Contents.OfType<FunctionCallContent>().Select(c => c.Name).ToList();
					if (calls.Count != 0)
					{
						toolsCalls.AddRange(calls);
						continue;
					}

					if (string.IsNullOrWhiteSpace(message.Text))
					{
						continue;
					}

					if (message.Role == ChatRole.Tool)
					{
						toolsCalls.Add(message.Text);
					}
					else
					{
						if (message.Role == ChatRole.User)
						{
							message.AuthorName = "User";
						}

						message.AdditionalProperties ??= [];

						if (!message.AdditionalProperties.Any(x => x.Key == "tool_call"))
						{
							message.AdditionalProperties.TryAdd("tool_call", "");
						}

						if (toolsCalls.Count != 0)
						{
							message.AdditionalProperties["tool_call"] = string.Join(", ", toolsCalls);
							toolsCalls.Clear();
						}

						cleanedChatHistory.Add(message);
					}
				}
			}

			session.SetInMemoryChatHistory(cleanedChatHistory);
		}

		public async IAsyncEnumerable<AgentResponseUpdate> AskQuestion(string input)
		{
			logger.StartAgent(mainAgent.Name ?? "<????>");

			// The system prompt embeds today's date; rebuild the agent (the session is kept) when a chat spans midnight.
			var today = DateOnly.FromDateTime(DateTime.UtcNow);
			if (today != agentDate)
			{
				mainAgent = GhostfolioSidekick.Create(chatClient, allTools);
				agentDate = today;
			}

			if (session == null)
			{
				session = await mainAgent.CreateSessionAsync();
			}

			await foreach (var update in mainAgent.RunStreamingAsync(input, session))
			{
				logger.StartAgent(update.AuthorName ?? mainAgent.Name ?? string.Empty);
				yield return update;
			}

			logger.StartAgent(string.Empty);
		}

		public Task InitializeAsync(Progress<InitializeProgress> progress)
		{
			return chatClient.InitializeAsync(progress);
		}

		public void ClearMemory()
		{
			session = null;
		}
	}
}
