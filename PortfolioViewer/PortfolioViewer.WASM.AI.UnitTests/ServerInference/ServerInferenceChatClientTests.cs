using System.Net;
using System.Text.Json;
using AwesomeAssertions;
using GhostfolioSidekick.AI.Common;
using GhostfolioSidekick.PortfolioViewer.WASM.AI.ServerInference;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Moq;

namespace GhostfolioSidekick.PortfolioViewer.WASM.AI.UnitTests.ServerInference
{
	/// <summary>
	/// Tests for <see cref="ServerInferenceChatClient"/> against a fake HTTP handler emulating the dotLLM OpenAI-compatible endpoint.
	/// </summary>
	public class ServerInferenceChatClientTests
	{
		private readonly Mock<ILogger<ServerInferenceChatClient>> _logger = new();

		[Fact]
		public async Task Streaming_NoTools_YieldsDeltaTokens()
		{
			var handler = new FakeHttpMessageHandler();
			handler.Enqueue(Sse(Delta("Hel"), Delta("lo")));
			var client = CreateClient(handler);

			var updates = await CollectAsync(client, [new ChatMessage(ChatRole.User, "hi")], null);

			updates.Select(u => u.Text).Should().Equal("Hel", "lo");
			handler.RequestBodies.Single().Should()
				.Contain("\"stream\":true")
				.And.Contain("\"role\":\"user\"")
				.And.Contain("hi");
		}

		[Fact]
		public async Task Streaming_WithTools_YieldsFunctionCallNotTokens()
		{
			var handler = new FakeHttpMessageHandler();
			handler.Enqueue(Sse(Delta(Envelope("my_tool", "{\"p\":\"v\"}"))));
			var client = CreateClient(handler);
			var tool = AIFunctionFactory.Create((string p) => Task.FromResult("result"), "my_tool");

			var updates = await CollectAsync(client, [new ChatMessage(ChatRole.User, "hi")], new ChatOptions { Tools = [tool] });

			updates.Should().HaveCount(1);
			var call = updates.Single().Contents.OfType<FunctionCallContent>().Single();
			call.Name.Should().Be("my_tool");
			call.CallId.Should().Be("call_1");
			call.Arguments!["p"].Should().Be("v");
		}

		[Fact]
		public async Task Streaming_MalformedToolCall_RetriesOnceWithHint()
		{
			var handler = new FakeHttpMessageHandler();
			handler.Enqueue(Sse(Delta("""{"tool_calls": [""")));
			handler.Enqueue(Sse(Delta(Envelope("my_tool", "{}"))));
			var client = CreateClient(handler);
			var tool = AIFunctionFactory.Create((string p) => Task.FromResult("result"), "my_tool");

			var updates = await CollectAsync(client, [new ChatMessage(ChatRole.User, "hi")], new ChatOptions { Tools = [tool] });

			handler.RequestBodies.Should().HaveCount(2);
			handler.RequestBodies[1].Should().Contain("Reply again");
			updates.SelectMany(u => u.Contents).OfType<FunctionCallContent>().Single().Name.Should().Be("my_tool");
		}

		[Fact]
		public async Task Streaming_WithTools_ProseAnswer_YieldsText()
		{
			var handler = new FakeHttpMessageHandler();
			handler.Enqueue(Sse(Delta("Hello there")));
			var client = CreateClient(handler);
			var tool = AIFunctionFactory.Create((string p) => Task.FromResult("result"), "my_tool");

			var updates = await CollectAsync(client, [new ChatMessage(ChatRole.User, "hi")], new ChatOptions { Tools = [tool] });

			updates.Should().HaveCount(1);
			updates.Single().Text.Should().Be("Hello there");
		}

		[Fact]
		public async Task Streaming_EndpointUnavailable_Throws()
		{
			var handler = new FakeHttpMessageHandler();
			handler.Enqueue("", 503);
			var client = CreateClient(handler);

			await Assert.ThrowsAsync<HttpRequestException>(async () => await CollectAsync(client, [new ChatMessage(ChatRole.User, "hi")], null));
		}

		[Fact]
		public async Task GetLoadedModelAsync_ReturnsFirstModelId()
		{
			var handler = new FakeHttpMessageHandler();
			handler.Enqueue("""{"data":[{"id":"Qwen3-0.6B-Q4_0.gguf"}]}""");

			var model = await CreateClient(handler).GetLoadedModelAsync();

			model.Should().Be("Qwen3-0.6B-Q4_0.gguf");
		}

		[Fact]
		public async Task GetLoadedModelAsync_EndpointUnavailable_ReturnsNull()
		{
			var handler = new FakeHttpMessageHandler();
			handler.Enqueue("", 503);

			var model = await CreateClient(handler).GetLoadedModelAsync();

			model.Should().BeNull();
		}

		[Fact]
		public async Task GetLoadedModelAsync_EmptyData_ReturnsNull()
		{
			var handler = new FakeHttpMessageHandler();
			handler.Enqueue("""{"data":[]}""");

			var model = await CreateClient(handler).GetLoadedModelAsync();

			model.Should().BeNull();
		}

		[Fact]
		public async Task InitializeAsync_EndpointReady_ReportsProgress()
		{
			var handler = new FakeHttpMessageHandler();
			handler.Enqueue("""{"data":[{"id":"m"}]}""");
			var progress = new ProgressRecorder();

			await CreateClient(handler).InitializeAsync(progress);

			progress.Reports.Select(r => r.Progress).Should().Equal(0, 100);
		}

		[Fact]
		public async Task InitializeAsync_EndpointUnavailable_Throws()
		{
			var handler = new FakeHttpMessageHandler();
			handler.Enqueue("", 503);

			await Assert.ThrowsAsync<InvalidOperationException>(() => CreateClient(handler).InitializeAsync(new ProgressRecorder()));
		}

		[Fact]
		public void Clone_CopiesChatMode()
		{
			var client = CreateClient(new FakeHttpMessageHandler());
			client.ChatMode = ChatMode.FunctionCalling;

			var clone = client.Clone();

			clone.ChatMode.Should().Be(ChatMode.FunctionCalling);
		}

		private ServerInferenceChatClient CreateClient(FakeHttpMessageHandler handler) =>
			new(new HttpClient(handler) { BaseAddress = new Uri("http://localhost/") }, _logger.Object);

		private static async Task<List<ChatResponseUpdate>> CollectAsync(ICustomChatClient client, List<ChatMessage> messages, ChatOptions? options)
		{
			var updates = new List<ChatResponseUpdate>();
			await foreach (var update in client.GetStreamingResponseAsync(messages, options))
			{
				updates.Add(update);
			}

			return updates;
		}

		private static string Sse(params string[] payloads) =>
			string.Join("\n\n", payloads.Select(p => $"data: {p}")) + "\n\ndata: [DONE]\n\n";

		private static string Delta(string content) =>
			JsonSerializer.Serialize(new { choices = new[] { new { delta = new { content } } } });

		private static string Envelope(string name, string arguments) =>
			JsonSerializer.Serialize(new
			{
				tool_calls = new[]
				{
					new { id = "call_1", type = "function", function = new { name, arguments } }
				}
			});

		private sealed class ProgressRecorder : IProgress<InitializeProgress>
		{
			public List<InitializeProgress> Reports { get; } = [];

			public void Report(InitializeProgress value) => Reports.Add(value);
		}

		private sealed class FakeHttpMessageHandler : HttpMessageHandler
		{
			private readonly Queue<(string Body, int Status)> _responses = [];

			public List<string> RequestBodies { get; } = [];

			public void Enqueue(string body, int status = 200) => _responses.Enqueue((body, status));

			protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
			{
				RequestBodies.Add(request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken));
				var (body, status) = _responses.Count > 0 ? _responses.Dequeue() : ("", 200);
				return new HttpResponseMessage((HttpStatusCode)status) { Content = new StringContent(body) };
			}
		}
	}
}
