using GhostfolioSidekick.PortfolioViewer.WASM.AI.WebLLM;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;
using Microsoft.JSInterop.Infrastructure;
using Moq;
using AwesomeAssertions;
using GhostfolioSidekick.AI.Common;

namespace GhostfolioSidekick.PortfolioViewer.WASM.AI.UnitTests.WebLLM
{
	/// <summary>
	/// Tests for WebLLMChatClient.InitializeAsync: the UI relies on a final progress report of 1.0 to leave
	/// the "Loading assistant..." state, and on the exception propagating when initialization fails.
	/// </summary>
	public class WebLLMChatClientInitializeTests : IDisposable
	{
		private readonly Mock<IJSRuntime> _mockJSRuntime;
		private readonly Mock<ILogger<WebLLMChatClient>> _mockLogger;
		private readonly TestAiModelSelector _modelSelector = new("test-model-a", "test-model-b");
		private readonly WebLLMChatClient _client;

		public WebLLMChatClientInitializeTests()
		{
			_mockJSRuntime = new Mock<IJSRuntime>();
			_mockLogger = new Mock<ILogger<WebLLMChatClient>>();
			_client = new WebLLMChatClient(_mockJSRuntime.Object, _mockLogger.Object, _modelSelector);
		}

		private static (Mock<IProgress<InitializeProgress>> Progress, List<InitializeProgress> Reports) CreateProgressReporter()
		{
			var reports = new List<InitializeProgress>();
			var progress = new Mock<IProgress<InitializeProgress>>();
			progress.Setup(p => p.Report(It.IsAny<InitializeProgress>()))
				.Callback<InitializeProgress>(reports.Add);

			return (progress, reports);
		}

		private void SetupModule(Mock<IJSObjectReference> module)
		{
			// The extension method InvokeVoidAsync resolves to the generic interface call with IJSVoidResult.
			module.Setup(m => m.InvokeAsync<IJSVoidResult>("initializeWebLLM", It.IsAny<object[]>()))
				.ReturnsAsync(default(IJSVoidResult)!);

			_mockJSRuntime.Setup(x => x.InvokeAsync<IJSObjectReference>("import", It.IsAny<object[]>()))
				.ReturnsAsync(module.Object);
		}

		[Fact]
		public async Task InitializeAsync_ShouldReportCompletionWhenInitializationSucceeds()
		{
			// Arrange
			var mockModule = new Mock<IJSObjectReference>();
			SetupModule(mockModule);

			var (progress, reports) = CreateProgressReporter();

			// Act
			await _client.InitializeAsync(progress.Object, TestContext.Current.CancellationToken);

			// Assert — the final report must reach 1.0 so the UI leaves the loading state even if the JS
			// "Finish loading on WebGPU" callback was dropped by the interop race.
			reports.Should().Contain(p => p.Progress == 1 && p.Message == "Ready");
		}

		[Fact]
		public async Task InitializeAsync_ShouldPassPreferenceLadderToJs()
		{
			// Arrange
			var mockModule = new Mock<IJSObjectReference>();
			object?[]? capturedArgs = null;
			mockModule.Setup(m => m.InvokeAsync<IJSVoidResult>("initializeWebLLM", It.IsAny<object[]>()))
				.Callback<string, object?[]>((_, args) => capturedArgs = args)
				.ReturnsAsync(default(IJSVoidResult)!);
			_mockJSRuntime.Setup(x => x.InvokeAsync<IJSObjectReference>("import", It.IsAny<object[]>()))
				.ReturnsAsync(mockModule.Object);

			var (progress, _) = CreateProgressReporter();

			// Act
			await _client.InitializeAsync(progress.Object, TestContext.Current.CancellationToken);

			// Assert — only the ladder and the DotNetObjectReference cross the JS boundary. A CancellationToken must
			// never be passed: Blazor JSON-serializes interop args and fails on WaitHandle.Handle (IntPtr).
			capturedArgs.Should().NotBeNull();
			capturedArgs!.Should().HaveCount(2);
			var ladder = Assert.IsType<string[]>(capturedArgs[0]);
			ladder.Should().BeEquivalentTo(new[] { "test-model-a", "test-model-b" });
		}

		[Fact]
		public async Task InitializeAsync_ShouldThrowAndNotReportCompletionWhenJsInitializationFails()
		{
			// Arrange
			var mockModule = new Mock<IJSObjectReference>();
			mockModule.Setup(m => m.InvokeAsync<IJSVoidResult>("initializeWebLLM", It.IsAny<object[]>()))
				.ThrowsAsync(new InvalidOperationException("WebGPU is not available on this device/browser; the local AI model cannot run."));
			_mockJSRuntime.Setup(x => x.InvokeAsync<IJSObjectReference>("import", It.IsAny<object[]>()))
				.ReturnsAsync(mockModule.Object);

			var (progress, reports) = CreateProgressReporter();

			// Act & Assert — the failure must propagate so the UI can surface it instead of spinning forever.
			var exception = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
				await _client.InitializeAsync(progress.Object, TestContext.Current.CancellationToken));

			exception.Message.Should().Contain("WebGPU is not available");
			reports.Should().NotContain(p => p.Progress == 1);
		}

		public void Dispose()
		{
			GC.SuppressFinalize(this);
			_client?.Dispose();
		}
	}
}
