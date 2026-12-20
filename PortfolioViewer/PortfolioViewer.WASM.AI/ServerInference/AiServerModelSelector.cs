using Microsoft.JSInterop;

namespace GhostfolioSidekick.PortfolioViewer.WASM.AI.ServerInference
{
	/// <summary>
	/// Tracks which model the user wants the inference server to run (persisted in localStorage).
	/// Server models are dynamic — they come from the OpenAI-compatible server itself (Ollama tags, llama.cpp file names, ...) —
	/// so there is no fixed catalog to validate against; the client validates the selection against the server's reported models.
	/// </summary>
	public interface IAiServerModelSelector
	{
		/// <summary>The selected server model id, or an empty string for Auto (use whatever the server serves by default).</summary>
		string SelectedId { get; }

		Task<string> LoadSelectionAsync();

		/// <summary>Persists the selection; a blank id selects Auto.</summary>
		Task SelectAsync(string id);
	}

	public class AiServerModelSelector(IJSRuntime jsRuntime) : IAiServerModelSelector
	{
		private const string StorageKey = "ghostfolioSidekick.aiServerModel";

		private string? selectedId;
		private Task? loadTask;

		public string SelectedId => selectedId ?? "";

		public async Task<string> LoadSelectionAsync()
		{
			await EnsureLoadedAsync();
			return SelectedId;
		}

		public async Task SelectAsync(string id)
		{
			// Let a pending initial load finish first, so it cannot clobber this selection with the stored value afterwards.
			await EnsureLoadedAsync();
			selectedId = id?.Trim() ?? "";
			try
			{
				await jsRuntime.InvokeVoidAsync("localStorage.setItem", StorageKey, selectedId);
			}
			catch (Exception)
			{
				// Persistence is best-effort: the selection stays valid in memory for this session.
			}
		}

		private async Task EnsureLoadedAsync()
		{
			loadTask ??= LoadStoredSelectionAsync();
			await loadTask;
		}

		private async Task LoadStoredSelectionAsync()
		{
			try
			{
				var stored = await jsRuntime.InvokeAsync<string?>("localStorage.getItem", StorageKey);
				selectedId = string.IsNullOrWhiteSpace(stored) ? "" : stored.Trim();
			}
			catch (Exception)
			{
				// localStorage unavailable (private mode, blocked): fall back to Auto.
				selectedId = "";
			}
		}
	}
}