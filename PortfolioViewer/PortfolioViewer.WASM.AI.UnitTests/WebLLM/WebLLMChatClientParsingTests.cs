using AwesomeAssertions;
using GhostfolioSidekick.AI.Common;
using GhostfolioSidekick.PortfolioViewer.WASM.AI.ToolCalling;
using GhostfolioSidekick.PortfolioViewer.WASM.AI.WebLLM;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;
using Moq;
using System.Diagnostics;
using System.Reflection;

namespace GhostfolioSidekick.PortfolioViewer.WASM.AI.UnitTests.WebLLM
{
	/// <summary>
	/// Additional tests targeting uncovered paths in WebLLMChatClient:
	/// tool-call JSON parsing, argument extraction, PrepareMessages logic, and streaming.
	/// </summary>
	public class WebLLMChatClientParsingTests : IDisposable
	{
		private readonly Mock<IJSRuntime> _mockJSRuntime;
		private readonly Mock<ILogger<WebLLMChatClient>> _mockLogger;
		private readonly Mock<IJSObjectReference> _mockModule;
		private readonly WebLLMChatClient _client;
		private readonly InteropInstance _interopInstance;

		public WebLLMChatClientParsingTests()
		{
			_mockJSRuntime = new Mock<IJSRuntime>();
			_mockLogger = new Mock<ILogger<WebLLMChatClient>>();
			_mockModule = new Mock<IJSObjectReference>();

			_mockJSRuntime
					.Setup(js => js.InvokeAsync<IJSObjectReference>("import", It.IsAny<object[]>()))
					.ReturnsAsync(_mockModule.Object);

				_mockModule
					.Setup(m => m.InvokeAsync<Microsoft.JSInterop.Infrastructure.IJSVoidResult>(
						It.IsAny<string>(), It.IsAny<object[]>()))
					.ReturnsAsync(default(Microsoft.JSInterop.Infrastructure.IJSVoidResult)!);

			var modelSelector = new TestAiModelSelector("chat-model", "thinking-model", "function-model");

			_client = new WebLLMChatClient(_mockJSRuntime.Object, _mockLogger.Object, modelSelector);

			_interopInstance = GetInteropInstance(_client);
		}

		private static InteropInstance GetInteropInstance(WebLLMChatClient client)
		{
			var field = typeof(WebLLMChatClient).GetField("interopInstance",
				BindingFlags.NonPublic | BindingFlags.Instance);
			return (InteropInstance)field!.GetValue(client)!;
		}

		private void EnqueueTextChunk(string text)
		{
			var message = new Message("assistant", text);
			var choice = new Choice(0, message, string.Empty, string.Empty);
			var completion = new WebLLMCompletion("id1", "obj", "model", "fp", [choice], null);
			_interopInstance.ReceiveChunkCompletion(completion);
		}

		private void EnqueueStreamComplete()
		{
			var usage = new Usage(10, 5, 15);
			var completion = new WebLLMCompletion("id-done", "obj", "model", "fp", null, usage);
			_interopInstance.ReceiveChunkCompletion(completion);
		}

		// ── Streaming plain text response ─────────────────────────────────────────

		[Fact]
		public async Task GetResponseAsync_WithPlainText_ReturnsAssembledText()
		{
			EnqueueTextChunk("Hello ");
			EnqueueTextChunk("world");
			EnqueueStreamComplete();

			var messages = new List<ChatMessage>
			{
				new(ChatRole.User, "Hi there"),
			};

			var response = await _client.GetResponseAsync(messages, cancellationToken: TestContext.Current.CancellationToken);

			response.Text.Should().Be("Hello world");
		}

		[Fact]
		public async Task GetStreamingResponseAsync_WithEmptyMessageList_YieldsEmptyUpdate()
		{
			var messages = new List<ChatMessage>
			{
				new(ChatRole.User, "   "),
			};

			var updates = new List<ChatResponseUpdate>();
			await foreach (var u in _client.GetStreamingResponseAsync(messages, cancellationToken: TestContext.Current.CancellationToken))
			{
				updates.Add(u);
			}

			updates.Should().HaveCount(1);
			updates[0].Text.Should().BeNullOrEmpty();
		}

		// ── System prompt injection ────────────────────────────────────────────────

		[Fact]
		public async Task GetStreamingResponseAsync_WithSystemInstruction_InjectsSystemMessage()
		{
			EnqueueTextChunk("Answer");
			EnqueueStreamComplete();

			var messages = new List<ChatMessage>
			{
				new(ChatRole.User, "Question?"),
			};

			var options = new ChatOptions
			{
				Instructions = "You are a helpful assistant.",
			};

			var updates = new List<ChatResponseUpdate>();
			await foreach (var u in _client.GetStreamingResponseAsync(messages, options, TestContext.Current.CancellationToken))
			{
				updates.Add(u);
			}

			updates.Should().NotBeEmpty();
		}

		[Fact]
		public async Task GetStreamingResponseAsync_WithExistingSystemMessage_DoesNotDuplicateSystemPrompt()
		{
			EnqueueTextChunk("Answer");
			EnqueueStreamComplete();

			var messages = new List<ChatMessage>
			{
				new(ChatRole.System, "Existing system prompt"),
				new(ChatRole.User, "Question?"),
			};

			var options = new ChatOptions
			{
				Instructions = "Alternative instruction",
			};

			var updates = new List<ChatResponseUpdate>();
			await foreach (var u in _client.GetStreamingResponseAsync(messages, options, TestContext.Current.CancellationToken))
			{
				updates.Add(u);
			}

			updates.Should().NotBeEmpty();
		}

		// ── Tool call JSON parsing ─────────────────────────────────────────────────

		[Fact]
		public async Task GetStreamingResponseAsync_WithToolCallJson_InvokesToolAndSynthesizes()
		{
			const string toolCallJson = """
				{ "tool_calls": [
					{
						"id": "call_001",
						"type": "function",
						"function": {
							"name": "my_tool",
							"arguments": "{\"param\": \"value\"}"
						}
					}
				] }
				""";

			EnqueueTextChunk(toolCallJson);
			EnqueueStreamComplete();

			EnqueueTextChunk("Synthesis answer");
			EnqueueStreamComplete();

			var toolMock = AIFunctionFactory.Create(
				(string param) => Task.FromResult($"Tool result for {param}"),
				"my_tool");

			var messages = new List<ChatMessage>
			{
				new(ChatRole.User, "Call the tool"),
			};

			var options = new ChatOptions
			{
				Tools = [toolMock],
			};

			var updates = new List<ChatResponseUpdate>();
			await foreach (var u in _client.GetStreamingResponseAsync(messages, options, TestContext.Current.CancellationToken))
			{
				updates.Add(u);
			}

			updates.Should().NotBeEmpty();
		}

		[Fact]
		public async Task GetStreamingResponseAsync_WithProseInsteadOfToolCall_EmitsProseAsAssistant()
		{
			const string proseResponse = "This is just plain prose, no JSON tool calls here.";

			EnqueueTextChunk(proseResponse);
			EnqueueStreamComplete();

			var toolMock = AIFunctionFactory.Create(
				(string param) => Task.FromResult("result"),
				"unused_tool");

			var messages = new List<ChatMessage>
			{
				new(ChatRole.User, "Tell me something"),
			};

			var options = new ChatOptions
			{
				Tools = [toolMock],
			};

			var updates = new List<ChatResponseUpdate>();
			await foreach (var u in _client.GetStreamingResponseAsync(messages, options, TestContext.Current.CancellationToken))
			{
				updates.Add(u);
			}

			updates.Should().NotBeEmpty();
			updates.Should().Contain(u => u.Text != null && u.Text.Contains("plain prose"));
		}

		[Fact]
		public async Task GetStreamingResponseAsync_WithThinkTagsInResponse_StripsThinkContent()
		{
			const string responseWithThink = "<think>Internal reasoning</think>Final answer";

			EnqueueTextChunk(responseWithThink);
			EnqueueStreamComplete();

			var toolMock = AIFunctionFactory.Create(
				(string p) => Task.FromResult("r"),
				"some_tool");

			var messages = new List<ChatMessage>
			{
				new(ChatRole.User, "Question"),
			};

			var options = new ChatOptions { Tools = [toolMock] };

			var updates = new List<ChatResponseUpdate>();
			await foreach (var u in _client.GetStreamingResponseAsync(messages, options, TestContext.Current.CancellationToken))
			{
				updates.Add(u);
			}

			var combinedText = string.Concat(updates.Select(u => u.Text));
			combinedText.Should().Contain("Final answer");
			combinedText.Should().NotContain("Internal reasoning");
		}

		[Fact]
		public async Task GetStreamingResponseAsync_WithJsonFencedToolCall_ParsesCorrectly()
		{
			const string fencedJson = """
				```json
				{ "tool_calls": [
					{
						"id": "call_xyz",
						"type": "function",
						"function": {
							"name": "my_tool",
							"arguments": "{\"x\": 42}"
						}
					}
				] }
				```
				""";

			EnqueueTextChunk(fencedJson);
			EnqueueStreamComplete();

			EnqueueTextChunk("Done");
			EnqueueStreamComplete();

			var toolMock = AIFunctionFactory.Create(
				(long x) => Task.FromResult($"Got {x}"),
				"my_tool");

			var messages = new List<ChatMessage> { new(ChatRole.User, "Do something") };
			var options = new ChatOptions { Tools = [toolMock] };

			var updates = new List<ChatResponseUpdate>();
			await foreach (var u in _client.GetStreamingResponseAsync(messages, options, TestContext.Current.CancellationToken))
			{
				updates.Add(u);
			}

			updates.Should().NotBeEmpty();
		}

		[Fact]
		public async Task GetStreamingResponseAsync_WithToolCallArgumentsAsObject_ParsesCorrectly()
		{
			const string toolCallJson = """
				{ "tool_calls": [
					{
						"id": "call_002",
						"type": "function",
						"function": {
							"name": "my_tool",
							"arguments": {"param": "hello"}
						}
					}
				] }
				""";

			EnqueueTextChunk(toolCallJson);
			EnqueueStreamComplete();

			EnqueueTextChunk("Synthesized");
			EnqueueStreamComplete();

			var toolMock = AIFunctionFactory.Create(
				(string param) => Task.FromResult($"result: {param}"),
				"my_tool");

			var messages = new List<ChatMessage> { new(ChatRole.User, "Go") };
			var options = new ChatOptions { Tools = [toolMock] };

			var updates = new List<ChatResponseUpdate>();
			await foreach (var u in _client.GetStreamingResponseAsync(messages, options, TestContext.Current.CancellationToken))
			{
				updates.Add(u);
			}

			updates.Should().NotBeEmpty();
		}

		[Fact]
		public async Task GetStreamingResponseAsync_WithUnknownToolName_ContinuesAndSynthesizes()
		{
			const string toolCallJson = """
				{ "tool_calls": [
					{
						"id": "call_003",
						"type": "function",
						"function": {
							"name": "nonexistent_tool",
							"arguments": "{}"
						}
					}
				] }
				""";

			EnqueueTextChunk(toolCallJson);
			EnqueueStreamComplete();

			EnqueueTextChunk("Sorry, tool not found response.");
			EnqueueStreamComplete();

			var toolMock = AIFunctionFactory.Create(
				(string p) => Task.FromResult("result"),
				"existing_tool");

			var messages = new List<ChatMessage> { new(ChatRole.User, "Use nonexistent tool") };
			var options = new ChatOptions { Tools = [toolMock] };

			var updates = new List<ChatResponseUpdate>();
			await foreach (var u in _client.GetStreamingResponseAsync(messages, options, TestContext.Current.CancellationToken))
			{
				updates.Add(u);
			}

			updates.Should().NotBeEmpty();
		}

		[Fact]
		public async Task GetStreamingResponseAsync_WithEmptyToolCallsArray_EmitsProse()
		{
			const string emptyToolCalls = """{ "tool_calls": [] }""";

			EnqueueTextChunk(emptyToolCalls);
			EnqueueStreamComplete();

			var toolMock = AIFunctionFactory.Create(
				(string p) => Task.FromResult("result"),
				"some_tool");

			var messages = new List<ChatMessage> { new(ChatRole.User, "Hi") };
			var options = new ChatOptions { Tools = [toolMock] };

			var updates = new List<ChatResponseUpdate>();
			await foreach (var u in _client.GetStreamingResponseAsync(messages, options, TestContext.Current.CancellationToken))
			{
				updates.Add(u);
			}

			updates.Should().NotBeEmpty();
		}

		[Fact]
		public async Task GetStreamingResponseAsync_WithMalformedToolCall_RetriesOnceWithJsonOnly()
		{
			var calls = new List<object?[]>();
			_mockModule
				.Setup(m => m.InvokeAsync<Microsoft.JSInterop.Infrastructure.IJSVoidResult>("completeStreamWebLLM", It.IsAny<object[]>()))
				.Callback<string, object[]>((_, args) =>
				{
					calls.Add(args);
					EnqueueTextChunk(calls.Count == 1
						? """{"tool_calls":[{"id":"call_1","type":"function","function":{"name":"some_tool","arguments":"{\"p\":"""
						: """{"tool_calls":[{"id":"call_1","type":"function","function":{"name":"some_tool","arguments":"{}"}}]}""");
					EnqueueStreamComplete();
				})
				.ReturnsAsync(default(Microsoft.JSInterop.Infrastructure.IJSVoidResult)!);

			var tool = AIFunctionFactory.Create((string p) => Task.FromResult("result"), "some_tool");
			var options = new ChatOptions { Tools = [tool] };

			var updates = new List<ChatResponseUpdate>();
			await foreach (var u in _client.GetStreamingResponseAsync([new(ChatRole.User, "Hi")], options, TestContext.Current.CancellationToken))
			{
				updates.Add(u);
			}

			calls.Should().HaveCount(2);
			calls[0][3].Should().BeNull();
			calls[1][3].Should().Be(ToolEnvelope.ToolCallEnvelopeSchema);
			updates.SelectMany(u => u.Contents).OfType<FunctionCallContent>().Should().ContainSingle(c => c.Name == "some_tool");
		}

		[Fact]
		public async Task GetStreamingResponseAsync_WithMalformedToolCallTwice_EmitsFallbackMessage()
		{
			var calls = new List<object?[]>();
			_mockModule
				.Setup(m => m.InvokeAsync<Microsoft.JSInterop.Infrastructure.IJSVoidResult>("completeStreamWebLLM", It.IsAny<object[]>()))
				.Callback<string, object[]>((_, args) =>
				{
					calls.Add(args);
					EnqueueTextChunk("""{"tool_calls": [""");
					EnqueueStreamComplete();
				})
				.ReturnsAsync(default(Microsoft.JSInterop.Infrastructure.IJSVoidResult)!);

			var tool = AIFunctionFactory.Create((string p) => Task.FromResult("result"), "some_tool");
			var options = new ChatOptions { Tools = [tool] };

			var updates = new List<ChatResponseUpdate>();
			await foreach (var u in _client.GetStreamingResponseAsync([new(ChatRole.User, "Hi")], options, TestContext.Current.CancellationToken))
			{
				updates.Add(u);
			}

			calls.Should().HaveCount(2);
			string.Concat(updates.Select(u => u.Text)).Should().Be(ToolEnvelope.MalformedToolCallFallbackMessage);
			updates.SelectMany(u => u.Contents).OfType<FunctionCallContent>().Should().BeEmpty();
		}

		// ── Tool-result follow-up (tools stripped for the prose answer) ─────────────

		[Fact]
		public async Task GetStreamingResponseAsync_WhenLastMessageIsToolResult_StripsToolsForProseAnswer()
		{
			var capturedArgs = new List<object?[]>();
			// Enqueue inside the callback so the stream cannot complete before the start call is captured.
			_mockModule
				.Setup(m => m.InvokeAsync<Microsoft.JSInterop.Infrastructure.IJSVoidResult>("completeStreamWebLLM", It.IsAny<object[]>()))
				.Callback<string, object[]>((_, args) =>
				{
					capturedArgs.Add(args);
					EnqueueTextChunk("Final answer");
					EnqueueStreamComplete();
				})
				.ReturnsAsync(default(Microsoft.JSInterop.Infrastructure.IJSVoidResult)!);

			var tool = AIFunctionFactory.Create((string p) => Task.FromResult("result"), "some_tool");
			var options = new ChatOptions { Tools = [tool] };
			var messages = new List<ChatMessage>
			{
				new(ChatRole.User, "Original question"),
				new(ChatRole.Tool, [new FunctionResultContent("call_1", "tool data")]),
			};

			var updates = new List<ChatResponseUpdate>();
			await foreach (var u in _client.GetStreamingResponseAsync(messages, options, TestContext.Current.CancellationToken))
			{
				updates.Add(u);
			}

			options.Tools.Should().NotBeNull("because the original options must not be mutated");
			capturedArgs.Should().ContainSingle();
			var messagesJson = System.Text.Json.JsonSerializer.Serialize(capturedArgs[0][0]);
			messagesJson.Should().NotContain("some_tool", "because tools are stripped once results are replayed");
			messagesJson.Should().Contain("tool data");
			updates.Select(u => u.Role).Should().OnlyContain(r => r == ChatRole.Assistant);
		}

		// ── Faulted start (JS side failed to begin streaming) ───────────────────────

		[Fact]
		public async Task GetResponseAsync_WhenStartFails_PropagatesException()
		{
			_mockModule
				.Setup(m => m.InvokeAsync<Microsoft.JSInterop.Infrastructure.IJSVoidResult>("completeStreamWebLLM", It.IsAny<object[]>()))
				.ThrowsAsync(new InvalidOperationException("GPU out of memory"));

			var ex = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
				await _client.GetResponseAsync([new(ChatRole.User, "Hi")], cancellationToken: TestContext.Current.CancellationToken));

			ex.Message.Should().Be("GPU out of memory");
		}

		// ── Cancellation mid-stream interrupts the JS side ───────────────────────────

		[Fact]
		public async Task StartStreaming_WhenTokenCanceledMidStream_CallsInterruptWebLLM()
		{
			var started = false;
			var pendingStream = new TaskCompletionSource<Microsoft.JSInterop.Infrastructure.IJSVoidResult>(TaskCreationOptions.RunContinuationsAsynchronously);
			_mockModule
				.Setup(m => m.InvokeAsync<Microsoft.JSInterop.Infrastructure.IJSVoidResult>("completeStreamWebLLM", It.IsAny<object[]>()))
				.Callback(() => started = true)
				.Returns(new ValueTask<Microsoft.JSInterop.Infrastructure.IJSVoidResult>(pendingStream.Task));

			var interrupted = false;
			// The extension method InvokeVoidAsync resolves to the 2-arg interface call with an empty args array.
			_mockModule
				.Setup(m => m.InvokeAsync<Microsoft.JSInterop.Infrastructure.IJSVoidResult>("interruptWebLLM", It.IsAny<object[]>()))
				.Callback(() => interrupted = true)
				.ThrowsAsync(new InvalidOperationException("interrupt failed"));

			var cts = new CancellationTokenSource();
			var method = typeof(WebLLMChatClient).GetMethod("StartStreamingAsync", BindingFlags.NonPublic | BindingFlags.Instance)!;
			method.Invoke(_client, [new List<ChatMessage> { new(ChatRole.User, "Hi") }, false, false, cts.Token]);

			var stopwatch = Stopwatch.StartNew();
			while (!started && stopwatch.Elapsed < TimeSpan.FromSeconds(5))
			{
				await Task.Delay(10, TestContext.Current.CancellationToken);
			}
			started.Should().BeTrue("because the JS stream should have been started");

			cts.Cancel();

			stopwatch.Restart();
			while (!interrupted && stopwatch.Elapsed < TimeSpan.FromSeconds(5))
			{
				await Task.Delay(10, TestContext.Current.CancellationToken);
			}

			interrupted.Should().BeTrue("because cancelling the token must interrupt the JS stream");
		}

		// ── AssistantMessage-as-User fix ───────────────────────────────────────────

		[Fact]
		public async Task GetStreamingResponseAsync_WithAssistantAsLastMessage_ConvertsToUser()
		{
			EnqueueTextChunk("Response");
			EnqueueStreamComplete();

			var messages = new List<ChatMessage>
			{
				new(ChatRole.User, "Original question"),
				new(ChatRole.Assistant, "Prior assistant answer"),
			};

			var updates = new List<ChatResponseUpdate>();
			await foreach (var u in _client.GetStreamingResponseAsync(messages, cancellationToken: TestContext.Current.CancellationToken))
			{
				updates.Add(u);
			}

			updates.Should().NotBeEmpty();
		}

		public void Dispose()
		{
			GC.SuppressFinalize(this);
			_client?.Dispose();
		}
	}
}
