using GhostfolioSidekick.AI.Agents;
using GhostfolioSidekick.AI.Common;
using GhostfolioSidekick.PortfolioViewer.WASM.AI.AiInference;
using GhostfolioSidekick.PortfolioViewer.WASM.AI.ServerInference;
using GhostfolioSidekick.PortfolioViewer.WASM.AI.WebLLM;
using Markdig;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.AI;
using Microsoft.JSInterop;

namespace GhostfolioSidekick.PortfolioViewer.WASM.Components.Chat
{
	public partial class ChatOverlay : ComponentBase, IDisposable
	{
		[Inject] private IJSRuntime JS { get; set; }
		[Inject] private ICustomChatClient ChatClient { get; set; } = default!;
		[Inject] private ServerInferenceChatClient ServerChatClient { get; set; } = default!;

		private bool IsOpen;
		private string CurrentMessage = "";
		private bool IsBotTyping;
		private bool IsInitialized; // Flag to track initialization
		private bool initializing;  // An initialization is in flight (prevents concurrent runs)
		private string? initializedSelection; // SelectionValue that IsInitialized refers to; a selection change makes it stale
		private string? initError;   // Last initialization failure, shown instead of the loading indicator
		private bool wakeLockActive; // Track wake lock status

		private readonly Progress<InitializeProgress> progress = new();
		private string streamingAuthor = string.Empty;
		private InitializeProgress lastProgress = new(0);

		private bool disposed; // set in Dispose() so late progress reports cannot touch a dead component

		private readonly List<ChatMessage> memory = [];
		private readonly AgentOrchestrator orchestrator;
		private readonly AgentLogger agentLogger;
		private readonly IAiModelSelector modelSelector;
		private readonly IAiInferenceModeSelector inferenceModeSelector;
		private readonly IAiServerModelSelector serverModelSelector;
		private string selectedModel = AiModelCatalog.Auto;
		private string? effectiveModelId;

		// Server models are dynamic (whatever the OpenAI-compatible server reports, e.g. Ollama tags): "" = Auto.
		private IReadOnlyList<string> serverModels = [];
		private string selectedServerModel = "";

		internal IReadOnlyList<AiModelOption> ModelOptions => AiModelCatalog.Options;
		internal IReadOnlyList<string> ServerModels => serverModels;
		internal string SelectedModel => selectedModel;
		// The selector locks only while a backend is actually starting up; picking a model before the first message must stay possible.
		internal bool IsBusy => IsBotTyping || initializing;
		internal bool IsServerInference => inferenceModeSelector.Selected == AiInferenceMode.Server;
		internal AiInferenceMode InferenceMode => inferenceModeSelector.Selected;

		internal string? EffectiveModelLabel => IsServerInference
			? AiModelCatalog.FindByServerModel(effectiveModelId)?.Label ?? effectiveModelId
			: AiModelCatalog.Find(effectiveModelId)?.Label;

		internal string EffectiveModelBadgeTitle => IsServerInference
			? "The model running on the server."
			: "The model actually running on this device (a lighter fallback may be active).";

		internal string CurrentAgentName => agentLogger.CurrentAgentName;

		internal string CurrentAgentFunction => agentLogger.CurrentAgentFunction;

		// Model output is untrusted: DisableHtml escapes any raw HTML in the text instead of rendering it.
		private readonly MarkdownPipeline pipeline = new MarkdownPipelineBuilder().UseAdvancedExtensions().DisableHtml().Build();

		public ChatOverlay(IJSRuntime JS, AgentOrchestrator agentOrchestrator, AgentLogger agentLogger, IAiModelSelector modelSelector, IAiInferenceModeSelector inferenceModeSelector, IAiServerModelSelector serverModelSelector)
		{
			orchestrator = agentOrchestrator;
			this.agentLogger = agentLogger;
			this.JS = JS;
			this.modelSelector = modelSelector;
			this.inferenceModeSelector = inferenceModeSelector;
			this.serverModelSelector = serverModelSelector;
			progress.ProgressChanged += OnWebLlmInitialization;

			// Subscribe to AgentLogger event
			agentLogger.CurrentAgentNameChanged += OnCurrentAgentNameChanged;
		}

		private bool modelSelectionLoaded;

		protected override async Task OnAfterRenderAsync(bool firstRender)
		{
			if (!modelSelectionLoaded)
			{
				modelSelectionLoaded = true;
				await modelSelector.LoadSelectionAsync();
				selectedServerModel = await serverModelSelector.LoadSelectionAsync();
				await inferenceModeSelector.LoadSelectionAsync();

				// Server mode offers the server's own models (OpenAI-compatible /v1/models, e.g. Ollama tags): load them into the dropdown.
				if (inferenceModeSelector.Selected == AiInferenceMode.Server)
				{
					await EnsureServerModelsAsync();
					selectedModel = selectedServerModel == "" ? AiModelCatalog.Auto : selectedServerModel;
				}
				else
				{
					selectedModel = modelSelector.SelectedId;
				}

				StateHasChanged();
			}
		}

		/// <summary>
		/// Loads the models the inference server reports and drops a persisted selection the server no longer serves.
		/// A null list means the server could not be reached: keep the current list and selection untouched.
		/// </summary>
		private async Task EnsureServerModelsAsync()
		{
			IReadOnlyList<string>? models;
			try
			{
				models = await ServerChatClient.GetAvailableModelsAsync();
			}
			catch (Exception ex)
			{
				Console.WriteLine($"Failed to load the server model list: {ex.Message}");
				return;
			}

			if (models is null)
			{
				// Unreachable right now: keep what we have; initialization surfaces the real error when a message is sent.
				return;
			}

			serverModels = models;

			if (selectedServerModel != "" && !models.Contains(selectedServerModel, StringComparer.OrdinalIgnoreCase))
			{
				selectedServerModel = "";
				if (inferenceModeSelector.Selected == AiInferenceMode.Server)
				{
					selectedModel = AiModelCatalog.Auto;
				}

				try
				{
					await serverModelSelector.SelectAsync("");
				}
				catch (Exception ex)
				{
					Console.WriteLine($"Failed to persist normalized server model selection: {ex.Message}");
				}
			}
		}

		private static string SelectionValue(AiInferenceMode mode, string modelId) => $"{mode.ToString().ToLowerInvariant()}:{modelId}";

		private async Task OnSelectionChanged(ChangeEventArgs e)
		{
			var value = e.Value?.ToString();
			if (value is null || !value.Contains(':'))
			{
				return;
			}

			var separatorIndex = value.IndexOf(':');
			var modePart = value[..separatorIndex];
			var modelId = value[(separatorIndex + 1)..];

			if (!Enum.TryParse<AiInferenceMode>(modePart, ignoreCase: true, out var mode))
			{
				return;
			}

			if (mode == AiInferenceMode.Server)
			{
				// Server models come from the server itself (no fixed catalog): accept Auto or any id the dropdown listed.
				if (string.IsNullOrWhiteSpace(modelId))
				{
					return;
				}

				selectedServerModel = modelId == AiModelCatalog.Auto ? "" : modelId;
				selectedModel = selectedServerModel == "" ? AiModelCatalog.Auto : selectedServerModel;

				// The list can change while the chat is open (models pulled/removed): re-fetch so the dropdown stays truthful.
				await EnsureServerModelsAsync();
			}
			else
			{
				if (!AiModelCatalog.IsKnown(modelId))
				{
					return;
				}

				selectedModel = modelId;
			}

			try
			{
				await inferenceModeSelector.SelectAsync(mode);
				if (mode == AiInferenceMode.Server)
				{
					await serverModelSelector.SelectAsync(selectedServerModel);
				}
				else
				{
					await modelSelector.SelectAsync(modelId);
				}
			}
			catch (Exception ex)
			{
				Console.WriteLine($"Failed to persist AI selection: {ex.Message}");
			}

			// The badge describes the running model, so a selection change makes it stale until the next message re-initializes.
			if (IsInitialized && initializedSelection != SelectionValue(inferenceModeSelector.Selected, selectedModel))
			{
				effectiveModelId = null;
			}
		}

		private void ClearChat()
		{
			memory.Clear();
			orchestrator.ClearMemory();
			CurrentMessage = string.Empty;
		}

		private async Task ToggleChat()
		{
			IsOpen = !IsOpen;

			if (IsOpen)
			{
				// Request wake lock when chat is opened. The model itself is not loaded here:
				// it starts downloading on the first sent message, so opening the chat stays instant.
				await RequestWakeLock();

				// Refresh the server's model list on every open: models can be pulled or removed between sessions.
				if (inferenceModeSelector.Selected == AiInferenceMode.Server)
				{
					await EnsureServerModelsAsync();
				}
			}
			else
			{
				// Release wake lock when chat is closed
				await ReleaseWakeLock();
			}
		}

		private async Task RequestWakeLock()
		{
			try
			{
				var result = await JS.InvokeAsync<bool>("wakeLockModule.requestWakeLock");
				wakeLockActive = result;
			}
			catch (Exception ex)
			{
				Console.WriteLine($"Error requesting wake lock: {ex.Message}");
			}

			StateHasChanged();
		}

		private async Task ReleaseWakeLock()
		{
			try
			{
				if (wakeLockActive)
				{
					_ = await JS.InvokeAsync<bool>("wakeLockModule.releaseWakeLock");
					wakeLockActive = false;
				}
			}
			catch (Exception ex)
			{
				Console.WriteLine($"Error releasing wake lock: {ex.Message}");
			}

			StateHasChanged();
		}

		private async Task InitializeLlmAsync()
		{
			if (initializing)
			{
				return; // an initialization is already in flight
			}

			initializing = true;
			initError = null;
			lastProgress = new(0); // reset so the selector re-locks while the new backend initializes
			StateHasChanged();

			try
			{
				await orchestrator.InitializeAsync(progress);
				IsInitialized = true;
				initializedSelection = SelectionValue(inferenceModeSelector.Selected, selectedModel);
				await RefreshEffectiveModelAsync();
			}
			catch (Exception e)
			{
				// Surface the failure in the overlay instead of leaving it on "Loading assistant..." forever.
				Console.WriteLine(e.Message);
				IsInitialized = false; // allow a retry when the chat is reopened or the selection changes
				initError = e.Message;
			}
			finally
			{
				initializing = false;
				StateHasChanged();
			}
		}

		private void RetryInitialization() => _ = InitializeLlmAsync();

		private async Task RefreshEffectiveModelAsync()
		{
			try
			{
				effectiveModelId = await ChatClient.GetLoadedModelAsync();
			}
			catch (Exception)
			{
				effectiveModelId = null;
			}
		}

		private void OnWebLlmInitialization(object? sender, InitializeProgress progress)
		{
			if (disposed || progress == null)
			{
				return;
			}

			lastProgress = progress;
			StateHasChanged();
		}

		private async Task StreamPromptRequest()
		{
			var input = CurrentMessage;
			if (string.IsNullOrWhiteSpace(input))
			{
				return; // don't start a model download for an empty message
			}

			// The backend initializes on the first sent message (or when the selection changed since),
			// so picking a model never triggers a download by itself.
			var selection = SelectionValue(inferenceModeSelector.Selected, selectedModel);
			if (!IsInitialized || initializedSelection != selection)
			{
				await InitializeLlmAsync();
			}

			if (!IsInitialized)
			{
				return; // initialization failed — the error panel is shown and the message stays in the input
			}

			// Add the user's message to the chat
			CurrentMessage = ""; // Clear the input field
			IsBotTyping = true; // Indicate that the bot is typing

			try
			{
				memory.Add(new ChatMessage(ChatRole.User, input) { AuthorName = "User" });

				// Send the messages to the chat client and process the response
				await foreach (var response in orchestrator.AskQuestion(input))
				{
					// Append the bot's streaming response
					streamingAuthor = response.AuthorName ?? string.Empty;

					var lastMemory = memory.LastOrDefault();
					if (lastMemory?.AuthorName != streamingAuthor)
					{
						lastMemory = new ChatMessage(ChatRole.Assistant, response.Text ?? string.Empty) { AuthorName = streamingAuthor };
						memory.Add(lastMemory);
					}

					var existingText = lastMemory.Text ?? string.Empty;
					lastMemory.Contents = [new TextContent(existingText + (response.Text ?? string.Empty))];

					// Scroll to the bottom of the chat
					await JS.InvokeVoidAsync("scrollToBottom", "chat-messages");
				}

				memory.Clear();
				memory.AddRange(orchestrator.History());

				IsBotTyping = false;
				streamingAuthor = string.Empty;

				StateHasChanged();

				// Scroll to the bottom of the chat
				await JS.InvokeVoidAsync("scrollToBottom", "chat-messages");
			}
			catch (Exception ex)
			{
				memory.Clear();
				memory.Add(new ChatMessage(ChatRole.System, $"Error: {ex.Message}"));
			}
		}

		private void OnCurrentAgentNameChanged()
		{
			InvokeAsync(StateHasChanged);
		}

		private async Task HandleInputKeyUp(KeyboardEventArgs e)
		{
			if (e.Key == "Enter" && !IsBotTyping)
			{
				await StreamPromptRequest();
			}
		}

		private static string GetBubbleStyle(ChatMessage? message)
		{
			const string baseStyle = "max-width: 85%; padding: 10px 14px; border-radius: 18px; font-size: 14px; box-shadow: 0 1px 4px rgba(0,0,0,0.1); ";

			if (message?.Role == ChatRole.User)
			{
				return baseStyle + "background-color: #dbeafe; align-self: flex-end;";
			}
			else if (message?.Role == ChatRole.Assistant)
			{
				return baseStyle + "background-color: #e0f7fa; align-self: flex-start; border: 1px solid #b2ebf2;";
			}
			else if (message?.Role == ChatRole.System)
			{
				return baseStyle + "background-color: #f3e5f5; align-self: center; font-style: italic;";
			}
			else
			{
				return baseStyle + "background-color: #ffffff; border: 1px solid #e5e7eb; align-self: flex-start;";
			}
		}

		public void Dispose()
		{
			disposed = true;

			// Release wake lock on disposal — fire-and-forget is intentional here as Dispose cannot be async
			if (wakeLockActive)
			{
				_ = ReleaseWakeLock();
			}

			progress.ProgressChanged -= OnWebLlmInitialization;

			// Unsubscribe from AgentLogger event
			agentLogger.CurrentAgentNameChanged -= OnCurrentAgentNameChanged;
		}
	}
}
