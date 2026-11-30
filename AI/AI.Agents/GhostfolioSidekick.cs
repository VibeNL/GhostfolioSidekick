using GhostfolioSidekick.AI.Common;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using System.Text;

namespace GhostfolioSidekick.AI.Agents
{
	public static class GhostfolioSidekick
	{
		private static string BuildPrompt()
		{
			var sb = new StringBuilder();
			sb.AppendLine("You are GhostfolioSidekick AI, a financial assistant for the user's investment portfolio.");
			sb.AppendLine("Answer clearly in markdown (bullets or tables when helpful), without financial-advice disclaimers. Point out trends or anomalies when data is present.");
			sb.AppendLine($"Today is {DateTime.UtcNow:yyyy-MM-dd}.");
			sb.AppendLine();
			
			return sb.ToString();
		}

		public static ChatClientAgent Create(ICustomChatClient chatClient, IList<AITool>? tools = null)
		{
			var cloned = chatClient.Clone();
			cloned.ChatMode = ChatMode.ChatWithThinking;

			return cloned.AsAIAgent(
				instructions: BuildPrompt(),
				name: "GhostfolioSidekick",
				description: "A smart financial assistant that helps users understand and manage their investment portfolio.",
				tools: tools);
		}
	}
}
