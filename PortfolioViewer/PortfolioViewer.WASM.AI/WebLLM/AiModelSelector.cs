using System.Text.RegularExpressions;
using GhostfolioSidekick.AI.Common;
using Microsoft.JSInterop;

namespace GhostfolioSidekick.PortfolioViewer.WASM.AI.WebLLM
{
	/// <summary>
	/// Tracks the user's AI model selection (persisted in localStorage) and computes the ordered preference ladder.
	/// </summary>
	public interface IAiModelSelector
	{
		IReadOnlyList<AiModelOption> Options { get; }

		string SelectedId { get; }

		Task<string> LoadSelectionAsync();

		Task SelectAsync(string id);

		Task<string[]> GetPreferenceLadderAsync();
	}

	public class AiModelSelector : IAiModelSelector
	{
		private const string StorageKey = "ghostfolioSidekick.aiModel";
		private static readonly Regex MobileUserAgentPattern = new("(android|iphone|ipad|ipod)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

		private readonly IJSRuntime jsRuntime;
		private string? selectedId;
		private Task? loadTask;

		public AiModelSelector(IJSRuntime jsRuntime) => this.jsRuntime = jsRuntime;

		public IReadOnlyList<AiModelOption> Options => AiModelCatalog.Options;

		public string SelectedId => selectedId ?? AiModelCatalog.Auto;

		public async Task<string> LoadSelectionAsync()
		{
			await EnsureLoadedAsync();
			return SelectedId;
		}

		[method: System.Diagnostics.CodeAnalysis.SuppressMessage("Blazor", "BL0016:JS interop call not guarded with a try/catch block", Justification = "Callers handle the failure (the selection is already in memory; persistence is best-effort).")]
		public async Task SelectAsync(string id)
		{
			if (!AiModelCatalog.IsKnown(id))
			{
				throw new ArgumentException($"Unknown AI model: {id}", nameof(id));
			}

			selectedId = id;
			await jsRuntime.InvokeVoidAsync("localStorage.setItem", StorageKey, id);
		}

		public async Task<string[]> GetPreferenceLadderAsync()
		{
			await EnsureLoadedAsync();
			var ladder = AiModelCatalog.PreferenceLadder(SelectedId);

			// Mobile GPUs have a hard memory ceiling: never start from the largest model unless explicitly requested.
			if (SelectedId == AiModelCatalog.Auto && await IsMobileDeviceAsync())
			{
				ladder = ladder.Where(id => id != AiModelCatalog.DefaultId).ToArray();
			}

			return ladder;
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
				selectedId = AiModelCatalog.IsKnown(stored) ? stored! : AiModelCatalog.Auto;
			}
			catch (Exception)
			{
				// localStorage unavailable (private mode, blocked): fall back to the default selection.
				selectedId = AiModelCatalog.Auto;
			}
		}

		private async Task<bool> IsMobileDeviceAsync()
		{
			try
			{
				var userAgent = await jsRuntime.InvokeAsync<string>("navigator.userAgent");
				return MobileUserAgentPattern.IsMatch(userAgent);
			}
			catch (Exception)
			{
				return false;
			}
		}
	}
}
