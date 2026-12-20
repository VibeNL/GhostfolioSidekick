using System.Net;
using System.Text.Json;
using AwesomeAssertions;
using GhostfolioSidekick.AI.Common;
using GhostfolioSidekick.PortfolioViewer.WASM.AI.ServerInference;
using GhostfolioSidekick.PortfolioViewer.WASM.AI.ToolCalling;
using GhostfolioSidekick.PortfolioViewer.WASM.AI.UnitTests.WebLLM;
using GhostfolioSidekick.PortfolioViewer.WASM.AI.WebLLM;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Moq;

namespace GhostfolioSidekick.PortfolioViewer.WASM.AI.UnitTests.ServerInference
{
	/// <summary>
	/// Tests for <see cref="ServerInferenceChatClient"/> against a fake HTTP handler emulating an OpenAI-compatible inference server.
	/// </summary>
	public class ServerInferenceChatClientTests
	{
		private readonly Mock<ILogger<ServerInferenceChatClient>> _logger = new();

		[Fact]
		public async Task Streaming_NoTools_YieldsDeltaTokens()
		{
			var handler = new FakeHttpMessageHandler();
			handler.Enqueue(StateJson("test-model")); // Auto resolution asks the server which model to use first.
			handler.Enqueue(Sse(Delta("Hel"), Delta("lo")));
			var client = CreateClient(handler);

			var updates = await CollectAsync(client, [new ChatMessage(ChatRole.User, "hi")], null);

			updates.Select(u => u.Text).Should().Equal("Hel", "lo");
			handler.RequestBodies.Last().Should()
				.Contain("\"model\":\"test-model\"")
				.And.Contain("\"stream\":true")
				.And.Contain("\"role\":\"user\"")
				.And.Contain("hi");
		}

		[Fact]
		public async Task Streaming_WithTools_YieldsFunctionCallNotTokens()
		{
			var handler = new FakeHttpMessageHandler();
			handler.Enqueue(StateJson("test-model"));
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
			handler.Enqueue(StateJson("test-model"));
			handler.Enqueue(Sse(Delta("""{"tool_calls": [""")));
			handler.Enqueue(Sse(Delta(Envelope("my_tool", "{}"))));
			var client = CreateClient(handler);
			var tool = AIFunctionFactory.Create((string p) => Task.FromResult("result"), "my_tool");

			var updates = await CollectAsync(client, [new ChatMessage(ChatRole.User, "hi")], new ChatOptions { Tools = [tool] });

			handler.RequestBodies.Should().HaveCount(3);
			handler.RequestBodies[2].Should().Contain("Reply again");
			updates.SelectMany(u => u.Contents).OfType<FunctionCallContent>().Single().Name.Should().Be("my_tool");
		}

		[Fact]
		public async Task Streaming_MalformedToolCallTwice_EmitsFallbackMessage()
		{
			var handler = new FakeHttpMessageHandler();
			handler.Enqueue(StateJson("test-model"));
			handler.Enqueue(Sse(Delta("""{"tool_calls": [""")));
			handler.Enqueue(Sse(Delta("""{"tool_calls":[{"id":"call_1","function":{"name":"my_tool" """)));
			var client = CreateClient(handler);
			var tool = AIFunctionFactory.Create((string p) => Task.FromResult("result"), "my_tool");

			var updates = await CollectAsync(client, [new ChatMessage(ChatRole.User, "hi")], new ChatOptions { Tools = [tool] });

			handler.RequestBodies.Should().HaveCount(3);
			string.Concat(updates.Select(u => u.Text)).Should().Be(ToolEnvelope.MalformedToolCallFallbackMessage);
			updates.SelectMany(u => u.Contents).OfType<FunctionCallContent>().Should().BeEmpty();
		}

		[Fact]
		public async Task Streaming_WithTools_ProseAnswer_YieldsText()
		{
			var handler = new FakeHttpMessageHandler();
			handler.Enqueue(StateJson("test-model"));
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
			handler.Enqueue("", 503); // model state probe fails
			handler.Enqueue("", 503); // completion endpoint fails
			var client = CreateClient(handler);

			await Assert.ThrowsAsync<HttpRequestException>(async () => await CollectAsync(client, [new ChatMessage(ChatRole.User, "hi")], null));
		}

		[Fact]
		public async Task Streaming_UserSelection_SendsSelectedModel()
		{
			var handler = new FakeHttpMessageHandler();
			handler.Enqueue(Sse(Delta("ok")));
			var client = CreateClient(handler, serverSelector: new TestServerModelSelector("qwen3:8b"));

			var updates = await CollectAsync(client, [new ChatMessage(ChatRole.User, "hi")], null);

			updates.Select(u => u.Text).Should().Equal("ok");

			// An explicit selection skips the server probe and names the model directly (OpenAI spec).
			handler.RequestBodies.Single().Should().Contain("\"model\":\"qwen3:8b\"");
		}

		[Fact]
		public async Task Streaming_AutoSelection_UsesFirstServerReportedModel()
		{
			var handler = new FakeHttpMessageHandler();
			handler.Enqueue("""{"loaded":null,"downloaded":[],"available":["qwen3:8b","qwen2.5:3b"]}""");
			handler.Enqueue(Sse(Delta("ok")));
			var client = CreateClient(handler);

			var updates = await CollectAsync(client, [new ChatMessage(ChatRole.User, "hi")], null);

			updates.Select(u => u.Text).Should().Equal("ok");
			handler.RequestBodies.Last().Should().Contain("\"model\":\"qwen3:8b\"");
		}

		[Fact]
		public async Task Streaming_ServerUnreachable_OmitsModelFromRequest()
		{
			var handler = new FakeHttpMessageHandler();
			handler.Enqueue("", 503); // model state probe fails: no model is known
			handler.Enqueue(Sse(Delta("ok")));
			var client = CreateClient(handler);

			var updates = await CollectAsync(client, [new ChatMessage(ChatRole.User, "hi")], null);

			updates.Select(u => u.Text).Should().Equal("ok");
			handler.RequestBodies.Last().Should().NotContain("\"model\"");
		}

		[Fact]
		public async Task Streaming_ModelRejected_RetriesWithServerDefault()
		{
			var handler = new FakeHttpMessageHandler();
			handler.Enqueue("", 404); // the server no longer serves the picked model
			handler.Enqueue("""{"loaded":"default-model","downloaded":[],"available":["default-model"]}""");
			handler.Enqueue(Sse(Delta("ok")));
			var serverSelector = new TestServerModelSelector("stale-model");
			var client = CreateClient(handler, serverSelector: serverSelector);

			var updates = await CollectAsync(client, [new ChatMessage(ChatRole.User, "hi")], null);

			updates.Select(u => u.Text).Should().Equal("ok");
			handler.RequestBodies.Should().HaveCount(3); // rejected pick, state probe (empty body), retry
			handler.RequestBodies[0].Should().Contain("\"model\":\"stale-model\"");
			handler.RequestBodies[1].Should().Be("", "the middle request is the model-state probe");
			handler.RequestBodies[2].Should().Contain("\"model\":\"default-model\"");
			serverSelector.SelectedId.Should().Be("", "the stale selection is dropped so the next message uses the server default");
		}

		[Fact]
		public async Task Streaming_ModelRejectedTwice_Throws()
		{
			var handler = new FakeHttpMessageHandler();
			handler.Enqueue("", 404);
			handler.Enqueue("""{"loaded":null,"downloaded":[],"available":[]}""");
			handler.Enqueue("", 404);
			var client = CreateClient(handler, serverSelector: new TestServerModelSelector("stale-model"));

			await Assert.ThrowsAsync<HttpRequestException>(async () => await CollectAsync(client, [new ChatMessage(ChatRole.User, "hi")], null));
		}

		[Fact]
		public async Task Streaming_UnrelatedBadRequest_ThrowsWithoutTouchingSelection()
		{
			// A 400 is a request error (e.g. context length), not a model rejection: it must not retry or wipe the user's pick.
			var handler = new FakeHttpMessageHandler();
			handler.Enqueue("""{"error":{"message":"context length exceeded"}}""", 400);
			var serverSelector = new TestServerModelSelector("qwen3:8b");
			var client = CreateClient(handler, serverSelector: serverSelector);

			await Assert.ThrowsAsync<HttpRequestException>(async () => await CollectAsync(client, [new ChatMessage(ChatRole.User, "hi")], null));

			handler.RequestBodies.Should().HaveCount(1, "a non-404 status is never retried");
			serverSelector.SelectedId.Should().Be("qwen3:8b");
		}

		[Fact]
		public async Task GetLoadedModelAsync_ReturnsLoadedFile()
		{
			var handler = new FakeHttpMessageHandler();
			handler.Enqueue("""{"loaded":"Qwen3-0.6B-Q8_0.gguf","downloaded":["Qwen3-0.6B-Q8_0.gguf"]}""");

			var model = await CreateClient(handler).GetLoadedModelAsync();

			model.Should().Be("Qwen3-0.6B-Q8_0.gguf");
		}

		[Fact]
		public async Task GetLoadedModelAsync_NothingLoaded_ReturnsResolvedSelection()
		{
			var handler = new FakeHttpMessageHandler();
			handler.Enqueue("""{"loaded":null,"downloaded":[]}""");

			var model = await CreateClient(handler).GetLoadedModelAsync();

			model.Should().Be("Qwen3-4B-Q4_K_M.gguf"); // default selector resolves to the 4B option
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
		public async Task InitializeAsync_ModelAlreadyLoaded_ReportsProgress()
		{
			var handler = new FakeHttpMessageHandler();
			handler.Enqueue("""{"loaded":"Qwen3-4B-Q4_K_M.gguf","downloaded":["Qwen3-4B-Q4_K_M.gguf"]}""");
			var progress = new ProgressRecorder();

			await CreateClient(handler).InitializeAsync(progress, TestContext.Current.CancellationToken);

			progress.Reports.Select(r => r.Progress).Should().Equal(0.0, 1.0);
		}

		[Fact]
		public async Task InitializeAsync_ModelNotLoaded_DownloadsAndLoads()
		{
			var handler = new FakeHttpMessageHandler();
			handler.Enqueue("""{"loaded":null,"downloaded":[]}""");
			handler.Enqueue(SelectSse(("started", "{}"), ("progress", """{"phase":"download","percent":50}"""), ("progress", """{"phase":"load"}"""), ("loaded", """{"file":"Qwen3-0.6B-Q8_0.gguf"}""")));
			var progress = new ProgressRecorder();

			await CreateClient(handler, new TestAiModelSelector("Qwen3-0.6B-q4f32_1-MLC")).InitializeAsync(progress, TestContext.Current.CancellationToken);

			handler.RequestBodies.Last().Should()
				.Contain("ggml-org/Qwen3-0.6B-GGUF")
				.And.Contain("Qwen3-0.6B-Q8_0.gguf");
			progress.Reports.Should().Contain(p => p.Message.Contains("Downloading model"));
			progress.Reports.Select(r => r.Progress).Last().Should().Be(1.0);
		}

		[Fact]
		public async Task InitializeAsync_SelectFails_Throws()
		{
			var handler = new FakeHttpMessageHandler();
			handler.Enqueue("""{"loaded":null,"downloaded":[]}""");
			handler.Enqueue(SelectSse(("started", "{}"), ("error", """{"message":"boom"}""")));

			var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => CreateClient(handler, new TestAiModelSelector("Qwen3-0.6B-q4f32_1-MLC")).InitializeAsync(new ProgressRecorder(), TestContext.Current.CancellationToken));
			ex.Message.Should().Contain("boom");
		}

		[Fact]
		public async Task InitializeAsync_EndpointUnavailable_Throws()
		{
			var handler = new FakeHttpMessageHandler();
			handler.Enqueue("", 503);

			await Assert.ThrowsAsync<InvalidOperationException>(() => CreateClient(handler).InitializeAsync(new ProgressRecorder(), TestContext.Current.CancellationToken));
		}

		[Fact]
		public async Task GetAvailableModelsAsync_ReturnsServerModels()
		{
			var handler = new FakeHttpMessageHandler();
			handler.Enqueue("""{"loaded":"qwen3:8b","downloaded":[],"available":["qwen3:8b","qwen2.5:3b"]}""");
			var client = CreateClient(handler);

			var models = await client.GetAvailableModelsAsync(TestContext.Current.CancellationToken);

			models.Should().Equal("qwen3:8b", "qwen2.5:3b");
		}

		[Fact]
		public async Task GetAvailableModelsAsync_ServerUnreachable_ReturnsNull()
		{
			// Null (not empty) lets the UI tell "couldn't ask" from "server has no models": a transient outage must not wipe the selection.
			var handler = new FakeHttpMessageHandler();
			handler.Enqueue("", 503);
			var client = CreateClient(handler);

			var models = await client.GetAvailableModelsAsync(TestContext.Current.CancellationToken);

			models.Should().BeNull();
		}

		[Fact]
		public async Task InitializeAsync_AnyAvailableModel_SkipsSelectRequest()
		{
			// Ollama-style server: /v1/models reports servable models; no llama.cpp-style selection/download is needed.
			var handler = new FakeHttpMessageHandler();
			handler.Enqueue("""{"loaded":"qwen3:8b","downloaded":[],"available":["qwen3:8b","qwen2.5:3b"]}""");
			var progress = new ProgressRecorder();

			await CreateClient(handler).InitializeAsync(progress, TestContext.Current.CancellationToken);

			handler.RequestBodies.Should().HaveCount(1, "only the model-state probe runs");
			progress.Reports.Select(r => r.Progress).Should().Equal(0.0, 1.0);
		}

		[Fact]
		public void Clone_CopiesChatMode()
		{
			var client = CreateClient(new FakeHttpMessageHandler());
			client.ChatMode = ChatMode.FunctionCalling;

			var clone = client.Clone();

			clone.ChatMode.Should().Be(ChatMode.FunctionCalling);
		}

		private ServerInferenceChatClient CreateClient(FakeHttpMessageHandler handler, IAiModelSelector? selector = null, IAiServerModelSelector? serverSelector = null) =>
			new(new HttpClient(handler) { BaseAddress = new Uri("http://localhost/") }, _logger.Object, selector ?? new TestAiModelSelector(), serverSelector ?? new TestServerModelSelector());

		/// <summary>Emulates the API service's model-state payload: the first available model is the server default.</summary>
		private static string StateJson(params string[] available) =>
			JsonSerializer.Serialize(new { loaded = available.Length > 0 ? available[0] : null, downloaded = Array.Empty<string>(), available });

		private static string SelectSse(params (string Event, string Data)[] events) =>
			string.Join("", events.Select(e => $"event: {e.Event}\ndata: {e.Data}\n\n"));

		private static async Task<List<ChatResponseUpdate>> CollectAsync(ServerInferenceChatClient client, List<ChatMessage> messages, ChatOptions? options)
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
