using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;

namespace GhostfolioSidekick.PortfolioViewer.WASM.AI.AiInference
{
	/// <summary>Where chat inference runs: in the browser (WebLLM/WebGPU) or on the external server (llama.cpp).</summary>
	public enum AiInferenceMode
	{
		Local,
		Server
	}

	/// <summary>Tracks the user's inference mode selection (persisted in localStorage), like the model selection.</summary>
	public interface IAiInferenceModeSelector
	{
		AiInferenceMode Selected { get; }

		Task<AiInferenceMode> LoadSelectionAsync();

		Task SelectAsync(AiInferenceMode mode);
	}

	/// <remarks>
	/// Server is the default: it avoids downloading multi-hundred-MB models into the browser unless the user explicitly opts into Local.
	/// </remarks>
	public class AiInferenceModeSelector(IJSRuntime jsRuntime, ILogger<AiInferenceModeSelector> logger) : IAiInferenceModeSelector
	{
		private const string StorageKey = "ghostfolioSidekick.aiInferenceMode";

		private AiInferenceMode selected = AiInferenceMode.Server;
		private Task? loadTask;

		public AiInferenceMode Selected => selected;

		public async Task<AiInferenceMode> LoadSelectionAsync()
		{
			loadTask ??= LoadStoredSelectionAsync();
			await loadTask;
			return selected;
		}

		public async Task SelectAsync(AiInferenceMode mode)
		{
			selected = mode;
			try
			{
				await jsRuntime.InvokeVoidAsync("localStorage.setItem", StorageKey, mode.ToString());
			}
			catch (Exception ex)
			{
				logger.LogWarning(ex, "Could not persist AI inference mode to localStorage; the selection applies for this session only");
			}
		}

		private async Task LoadStoredSelectionAsync()
		{
			try
			{
				var stored = await jsRuntime.InvokeAsync<string?>("localStorage.getItem", StorageKey);
				selected = Enum.TryParse(stored, ignoreCase: true, out AiInferenceMode mode) ? mode : AiInferenceMode.Server;
			}
			catch (Exception)
			{
				// localStorage unavailable (private mode, blocked): fall back to the default selection.
				selected = AiInferenceMode.Server;
			}
		}
	}
}
