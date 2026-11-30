using GhostfolioSidekick.AI.Common;
using GhostfolioSidekick.AI.Functions.OnlineSearch;
using Microsoft.Extensions.AI;
using System.ComponentModel;
using System.Text.RegularExpressions;

namespace GhostfolioSidekick.AI.Functions
{
	public partial class ResearchAgentFunction(
		IGoogleSearchService searchService,
		IChatClient chatService,
		ModelInfo modelInfo,
		AgentLogger agentLogger)
	{
		[Description("Research a topic on the web and return a summary")]
		public async Task<string> MultiStepResearch(
			[Description("The topic to research")] string topic,
			[Description("Aspects of the topic to research, in natural language")] string[] aspects)
		{
			agentLogger.StartFunction(nameof(MultiStepResearch));
			var aspectSummaries = new List<string>();
			foreach (var aspect in aspects)
			{
				var query = $"{topic} - {aspect}";
				agentLogger.StartFunction($"{nameof(MultiStepResearch)} Searching for: {query}");
				var searchResult = await searchService.SearchAsync(query);

				// One summarization call per aspect (instead of one per result) keeps on-device LLM calls to a minimum.
				var results = searchResult.Take(3).ToList();
				var perResultBudget = Math.Max(1, modelInfo.MaxTokens / Math.Max(1, results.Count));
				var combined = string.Join(Environment.NewLine, results.Select(r => TruncatePrompt(SanitizeText(r.Content ?? string.Empty), perResultBudget)));

				agentLogger.StartFunction($"{nameof(MultiStepResearch)} Summarizing results for: {aspect}");
				var aspectSynthesisPrompt = TruncatePrompt($"Summarize the following search results about '{aspect}' concisely.\n{combined}", modelInfo.MaxTokens);
				var aspectChatResult = await chatService.GetResponseAsync(aspectSynthesisPrompt);
				aspectSummaries.Add(aspectChatResult.Text.ToDisplayText());
			}

			// Synthesize the aspect summaries into a final summary
			agentLogger.StartFunction($"{nameof(MultiStepResearch)} Synthesizing final summary");

			if (aspectSummaries.Count == 1)
			{
				return aspectSummaries[0];
			}

			var finalPrompt = TruncatePrompt($"Synthesize the following aspect summaries into a concise overall summary.\n{string.Join(Environment.NewLine, aspectSummaries)}", modelInfo.MaxTokens);
			var finalChatResult = await chatService.GetResponseAsync(finalPrompt);
			return finalChatResult.Text.ToDisplayText();
		}

		internal static string SanitizeText(string input)
		{
			if (string.IsNullOrEmpty(input))
			{
				return string.Empty;
			}

			// Remove HTML tags
			var text = TagRegEx().Replace(input, string.Empty);

			// Optionally, decode HTML entities
			return System.Net.WebUtility.HtmlDecode(text).Trim();
		}

		[GeneratedRegex("<.*?>")]
		private static partial Regex TagRegEx();

		internal static string TruncatePrompt(string prompt, int maxTokens)
		{
			if (string.IsNullOrEmpty(prompt)) return string.Empty;
			return prompt.Length > maxTokens ? prompt[..maxTokens] : prompt;
		}
	}
}
