using GhostfolioSidekick.PortfolioViewer.WASM.AI.WebLLM;
using Microsoft.Extensions.AI;

namespace GhostfolioSidekick.PortfolioViewer.WASM.AI.UnitTests.WebLLM
{
	public class WebLLMChatClientMobileLimitsTests
	{
		[Fact]
		public void TruncateToolOutput_ShortOutput_IsUnchanged()
		{
			var output = new string('a', WebLLMChatClient.MaxToolOutputChars);

			Assert.Equal(output, WebLLMChatClient.TruncateToolOutput(output));
		}

		[Fact]
		public void TruncateToolOutput_LongOutput_IsCut()
		{
			var result = WebLLMChatClient.TruncateToolOutput(new string('a', WebLLMChatClient.MaxToolOutputChars + 1));

			Assert.EndsWith("[output truncated]", result);
			Assert.True(result.Length < WebLLMChatClient.MaxToolOutputChars + 50);
		}

		[Fact]
		public void TrimHistory_LongChat_KeepsSystemAndRecentWindowStartingAtUser()
		{
			var list = new List<ChatMessage> { new(ChatRole.System, "sys") };
			for (var i = 0; i < 20; i++)
			{
				list.Add(new ChatMessage(ChatRole.User, $"q{i}"));
				list.Add(new ChatMessage(ChatRole.Assistant, $"a{i}"));
			}

			var result = WebLLMChatClient.TrimHistory(list);

			Assert.Equal(ChatRole.System, result[0].Role);
			Assert.Equal(ChatRole.User, result[1].Role);
			Assert.True(result.Count <= WebLLMChatClient.MaxHistoryMessages + 1);
			Assert.Equal("a19", result[^1].Text);
		}

		[Fact]
		public void FlattenToolMessages_ReplaysOnlyCurrentResultsAsUserMessage()
		{
			var list = new List<ChatMessage>
			{
				new(ChatRole.User, "q"),
				new(ChatRole.Assistant, [new FunctionCallContent("1", "Tool", new Dictionary<string, object?>())]),
				new(ChatRole.Tool, [new FunctionResultContent("1", "data")]),
			};

			var result = WebLLMChatClient.FlattenToolMessages(list);

			Assert.Equal(2, result.Count);
			Assert.Equal(ChatRole.User, result[1].Role);
			Assert.Contains("data", result[1].Text);
		}

		[Fact]
		public void TrimHistory_ShortChat_IsUnchanged()
		{
			var list = new List<ChatMessage> { new(ChatRole.User, "q"), new(ChatRole.Assistant, "a") };

			Assert.Same(list, WebLLMChatClient.TrimHistory(list));
		}

		[Fact]
		public void TrimHistory_WindowStartingMidExchange_SkipsToFirstUser()
		{
			var list = new List<ChatMessage> { new(ChatRole.System, "sys") };
			list.Add(new ChatMessage(ChatRole.User, "q0"));
			for (var i = 0; i < 6; i++)
			{
				list.Add(new ChatMessage(ChatRole.Assistant, $"a{i}"));
				list.Add(new ChatMessage(ChatRole.User, $"q{i + 1}"));
			}
			var result = WebLLMChatClient.TrimHistory(list);

			Assert.Equal(ChatRole.System, result[0].Role);
			Assert.Equal("q1", result[1].Text);
			Assert.Equal(12, result.Count);
			Assert.Equal("q6", result[^1].Text);
		}
	}
}
