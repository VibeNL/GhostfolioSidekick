using GhostfolioSidekick.AI.Common;
using GhostfolioSidekick.PortfolioViewer.WASM.AI.ToolCalling;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;
using System.Runtime.CompilerServices;
using System.Text;

namespace GhostfolioSidekick.PortfolioViewer.WASM.AI.WebLLM
{
	[method: System.Diagnostics.CodeAnalysis.SuppressMessage("Blocker Code Smell", "S4462:Calls to \"async\" methods should not be blocking", Justification = "Constructor")]
	public partial class WebLLMChatClient(IJSRuntime jsRuntime, ILogger<WebLLMChatClient> logger, IAiModelSelector modelSelector) : ICustomChatClient
	{
		private InteropInstance interopInstance = new();

		private IJSObjectReference? module;

		private DotNetObjectReference<InteropInstance>? interopReference; // passed to the JS side for progress reporting; disposed with this client

		public ChatMode ChatMode { get; set; } = ChatMode.Chat;

		public async Task<ChatResponse> GetResponseAsync(
			IEnumerable<ChatMessage> messages,
			ChatOptions? options = null,
			CancellationToken cancellationToken = default)
		{
			return await GetStreamingResponseAsync(messages, options, cancellationToken).ToChatResponseAsync(cancellationToken);
		}

		public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
			IEnumerable<ChatMessage> messages,
			ChatOptions? options = null,
			[EnumeratorCancellation] CancellationToken cancellationToken = default)
		{
			ValidateInteropInstance();

			var materialized = messages.ToList();

			// The MAF function-invocation layer has just run the tools: let the model answer in prose without offering tools again.
			if (ToolEnvelope.EndsWithToolResults(materialized) && options?.Tools?.Count > 0)
			{
				options = options.Clone();
				options.Tools = null;
			}

			var convertedMessages = ToolEnvelope.PrepareMessages(materialized, options);
			if (IsEmptyMessageList(convertedMessages))
			{
				yield return new ChatResponseUpdate(ChatRole.Assistant, string.Empty);
				yield break;
			}

			// Thinking tokens are expensive on-device: skip them when the model only has to emit a tool-call JSON.
			var enableThinking = ChatMode == ChatMode.ChatWithThinking && !ToolEnvelope.HasTools(options);

			// A malformed tool-call JSON is retried once, with a correction hint and the JS side constrained to JSON output.
			for (var attempt = 0; attempt <= 1; attempt++)
			{
				var retry = attempt == 1;
				var state = new ToolEnvelope.ToolCallStreamState { AllowRetry = !retry };
				var attemptMessages = retry
				? [.. convertedMessages, new ChatMessage(ChatRole.User, ToolEnvelope.RetryHint)]
					: convertedMessages;
				var startTask = StartStreamingAsync(attemptMessages, enableThinking, retry, cancellationToken);

				try
				{
					await foreach (var update in ProcessStreamingResponseAsync(options, startTask, state, cancellationToken))
					{
						yield return update;
					}
				}
				finally
				{
					// Drop chunks left behind by a cancelled/failed stream (queue is shared between clones).
					interopInstance.WebLLMCompletions.Clear();
				}

				if (!state.Malformed)
				{
					yield break;
				}

				logger.LogWarning("Model produced a malformed tool call; retrying once with JSON-constrained output");
			}
		}

		private void ValidateInteropInstance()
		{
			if (interopInstance == null)
			{
				throw new NotSupportedException();
			}
		}

		private static bool IsEmptyMessageList(List<ChatMessage> messages)
		{
			return messages.Count == 0;
		}

		private Task StartStreamingAsync(List<ChatMessage> convertedMessages, bool enableThinking, bool jsonOnly, CancellationToken cancellationToken)
		{
			// The JS side is the source of truth (it may be running a lighter fallback); this is only the preferred default.
			var model = ResolveSelectedModel();
			return Task.Run(async () =>
			{
				try
				{
					var jsModule = await GetModule();
					await using var registration = cancellationToken.Register(() => _ = InterruptAsync(jsModule));
					await jsModule.InvokeVoidAsync(
						"completeStreamWebLLM",
						InteropInstance.ConvertMessage(convertedMessages),
						model,
						enableThinking,
						jsonOnly ? ToolEnvelope.ToolCallEnvelopeSchema : null
					);
				}
				catch (Exception ex)
				{
					logger.LogError(ex, "Failed to start WebLLM streaming completion");
					throw;
				}
			}, cancellationToken);
		}

		private string ResolveSelectedModel() =>
			string.Equals(modelSelector.SelectedId, AiModelCatalog.Auto, StringComparison.Ordinal)
				? AiModelCatalog.DefaultId
				: modelSelector.SelectedId;

		/// <summary>
		/// The model ID the JS engine actually has loaded — may be a lighter fallback than the selection.
		/// </summary>
		[method: System.Diagnostics.CodeAnalysis.SuppressMessage("Blazor", "BL0016:JS interop call not guarded with a try/catch block", Justification = "Callers treat any failure as 'model unknown' and handle it.")]
		public async Task<string?> GetLoadedModelAsync() =>
			await (await GetModule()).InvokeAsync<string?>("getLoadedModelWebLLM");

		private async Task InterruptAsync(IJSObjectReference jsModule)
		{
			try
			{
				await jsModule.InvokeVoidAsync("interruptWebLLM");
			}
			catch (Exception ex)
			{
				logger.LogWarning(ex, "Failed to interrupt WebLLM generation");
			}
		}

		private async IAsyncEnumerable<ChatResponseUpdate> ProcessStreamingResponseAsync(
			ChatOptions? options,
			Task startTask,
			ToolEnvelope.ToolCallStreamState state,
			[EnumeratorCancellation] CancellationToken cancellationToken)
		{
			var totalTextBuilder = new StringBuilder();

			while (true)
			{
				var response = TryDequeueResponse();
				if (response == null)
				{
					// Fail fast instead of spinning forever when the JS side failed to start (e.g. out of GPU memory).
					if (startTask.IsFaulted)
					{
						await startTask;
					}

					await Task.Delay(10, cancellationToken);
					continue;
				}

				if (response.IsStreamComplete)
				{
					foreach (var finalUpdate in ToolEnvelope.HandleStreamComplete(options, totalTextBuilder, state, logger))
					{
						yield return finalUpdate;
					}
					yield break;
				}

				// Suppress raw tool-call JSON tokens — only emit when not in tool-calling mode
				var content = ExtractContentFromResponse(response);
				if (content != null)
				{
					totalTextBuilder.Append(content);
					if (!ToolEnvelope.HasTools(options))
					{
						yield return CreateResponseUpdate(content);
					}
				}
			}
		}

		private WebLLMCompletion? TryDequeueResponse()
		{
			return interopInstance!.WebLLMCompletions.TryDequeue(out WebLLMCompletion? response)
				? response
				: null;
		}

		private static string? ExtractContentFromResponse(WebLLMCompletion response)
		{
			if (response.Choices?.Length > 0)
			{
				return response.Choices[0].Delta?.Content;
			}
			return null;
		}

		private ChatResponseUpdate CreateResponseUpdate(string content)
		{
			logger.LogDebug("{Role}: {Message}", ChatRole.Assistant, content);
			return new ChatResponseUpdate(ChatRole.Assistant, content);
		}

		public object? GetService(Type serviceType, object? serviceKey = null) => this;

		public async Task InitializeAsync(IProgress<InitializeProgress> OnProgress, CancellationToken cancellationToken = default)
		{
			// Call the `initialize` function in the JavaScript module
			interopInstance.SetProgressReporter(OnProgress);
			try
			{
				var models = await modelSelector.GetPreferenceLadderAsync();
				var reference = DotNetObjectReference.Create(interopInstance);
				interopReference?.Dispose(); // a re-initialization replaces the reference held by the JS side
				interopReference = reference;

				cancellationToken.ThrowIfCancellationRequested();
				// The token must not be passed as a JS argument: Blazor would JSON-serialize it and fail on WaitHandle.Handle.
				// Cancellation interrupts the in-flight initialization instead, mirroring StartStreamingAsync.
				var jsModule = await GetModule();
				using var registration = cancellationToken.Register(() => _ = InterruptAsync(jsModule));
				await jsModule.InvokeVoidAsync(
					"initializeWebLLM",
					models,
					reference);

				// The final JS report ("Finish loading on WebGPU") races this promise resolution through the interop channel
				// report completion ourselves so the UI always leaves the loading state.
				OnProgress.Report(new InitializeProgress(1, "Ready"));
			}
			catch (Exception ex)
			{
				logger.LogError(ex, "Failed to initialize WebLLM module");
				throw;
			}
			finally
			{
				// The reporter is owned by the caller (a UI component); drop it so late JS reports cannot reach a disposed subscriber.
				interopInstance.ClearProgressReporter();
			}
		}

		[method: System.Diagnostics.CodeAnalysis.SuppressMessage("Blazor", "BL0016:JS interop call not guarded with a try/catch block", Justification = "Callers (GetModule via InitializeAsync/StartStreamingAsync) guard and log the failure.")]
		public static async Task<IJSObjectReference> LoadJsModuleAsync(IJSRuntime jsRuntime, string path) =>
			await jsRuntime.InvokeAsync<IJSObjectReference>("import", path);

		private async Task<IJSObjectReference> GetModule()
		{
			if (interopInstance == null)
			{
				throw new NotSupportedException("Interop instance is not initialized.");
			}

			module = await LoadJsModuleAsync(jsRuntime, "./js/dist/webllm.interop.js");
			if (module == null)
			{
				throw new NotSupportedException("Module is not initialized.");
			}

			return module;
		}

		public ICustomChatClient Clone()
		{
			return new WebLLMChatClient(jsRuntime, logger, modelSelector)
			{
				interopInstance = interopInstance,
				module = module,
				ChatMode = ChatMode,
			};
		}

		public void Dispose()
		{
			interopInstance.ClearProgressReporter();
			interopReference?.Dispose();
			GC.SuppressFinalize(this);
		}

	}
}
