using GhostfolioSidekick.PortfolioViewer.WASM.Clients;
using GhostfolioSidekick.PortfolioViewer.WASM.Data.Models;
using GhostfolioSidekick.PortfolioViewer.WASM.Data.Services;
using GhostfolioSidekick.PortfolioViewer.WASM.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using System.Net.Http.Json;

namespace GhostfolioSidekick.PortfolioViewer.WASM.Pages
{
	public partial class Home : ComponentBase, IDisposable
	{
		[Inject]
		private PortfolioClient PortfolioClient { get; set; } = default!;

		[Inject] private IJSRuntime JSRuntime { get; set; } = default!;

		[Inject] private SyncStateService SyncState { get; set; } = default!;

		[Inject] private SyncOrchestrator SyncOrchestrator { get; set; } = default!;

		[Inject] private IVersionService VersionService { get; set; } = default!;

		[Inject] private HttpClient Http { get; set; } = default!;

		[Inject] private IHoldingsDataService HoldingsDataService { get; set; } = default!;

		[Inject] private IDividendsService DividendsService { get; set; } = default!;

		private IJSObjectReference? mermaidmodule;
		private Timer? refreshTimer;
		private Timer? versionCheckTimer;
		private ProgressRenderThrottler? _progressRenderThrottler;
		private ProgressRenderThrottler progressRenderThrottler => _progressRenderThrottler ??= new(() => InvokeAsync(StateHasChanged));

		// Sync/sync-progress state is owned by the singleton SyncStateService (driven by SyncOrchestrator);
		// delete-all-data progress stays page-local and is rendered through the throttler below.
		private bool IsDeletingData;
		private string DeleteCurrentAction = "Deleting all data...";
		private int DeleteProgress;

		private bool IsSyncing => SyncState.IsSyncing || IsDeletingData;
		private string CurrentAction => IsDeletingData ? DeleteCurrentAction : SyncState.CurrentAction;
		private int Progress => IsDeletingData ? DeleteProgress : SyncState.ProgressPercent;
		private DateTime? LastSyncTime => SyncState.LastSyncCompletedAt;
		private bool IsWakeLockActive => SyncState.ScreenWakeLockActive;

		private string _statusMessage = string.Empty;
		private bool _isError;

		private string ClientVersion = string.Empty;
		private string ServerVersion = string.Empty;
		private bool IsUpdateAvailable;

		private MigrationStatusViewModel? MigrationStatus;

		private bool IsLoading = true;
		private bool IsReloading;

		/// <summary>
		/// LocalDataReady captured at mount. The DataScopeSelector decision is sticky for the app
		/// lifetime, so a readiness transition from this baseline (sync completed while not ready, or
		/// local data deleted) must force an app-wide reload to re-decide Local vs Server.
		/// </summary>
		private bool _mountedLocalDataReady;

		/// <summary>One-shot guard so a terminal sync transition is handled exactly once per run.</summary>
		private bool _syncTransitionHandled;

		// Dashboard KPI data
		private List<HoldingDisplayModel> Holdings { get; set; } = [];
		private List<DividendModel> DashboardUpcomingDividends { get; set; } = [];
		private decimal TotalPortfolioValue { get; set; }
		private decimal TotalInvested { get; set; }
		private decimal TotalGainLoss { get; set; }
		private decimal TotalGainLossPercentage { get; set; }
		private string PortfolioCurrency { get; set; } = string.Empty;
		private HoldingDisplayModel? BestPerformer { get; set; }
		private HoldingDisplayModel? WorstPerformer { get; set; }
		private int HoldingCount { get; set; }
		private bool HasDashboardData { get; set; }

		private async Task RefreshPage()
		{
			IsReloading = true;
			try
			{
				await JSRuntime.InvokeVoidAsync("forceBlazorReload");
			}
			catch (Exception ex) when (ex is not OperationCanceledException)
			{
				Console.WriteLine($"Failed to force Blazor reload: {ex.Message}");
				throw;
			}
		}

		private async Task StartFullSync()
		{
			await StartSync(true);
		}

		private async Task StartSync()
		{
			await StartSync(false);
		}

		private async Task StartSync(bool forceFullSync)
		{
			_statusMessage = string.Empty;

			// The orchestrator owns the whole run: single-flight, wake lock, progress mapping into
			// SyncStateService (throttled), last-sync persistence and final state transitions.
			await SyncOrchestrator.StartSyncAsync(forceFullSync);

			// Reload dashboard KPIs so the page reflects whatever data now exists locally.
			await LoadDashboardDataAsync();

			_isError = SyncState.Phase == SyncPhase.Failed;
			if (_isError)
			{
				_statusMessage = $"Sync failed: {SyncState.LastError}";
			}
		}

		private async Task DeleteAllData()
		{
			// Show confirmation dialog
			bool confirmed;
			try
			{
				confirmed = await JSRuntime.InvokeAsync<bool>("confirm",
					"Are you sure you want to delete all data? This action cannot be undone and will remove all synced data from your local database.");
			}
			catch (Exception ex) when (ex is not OperationCanceledException)
			{
				Console.WriteLine($"Failed to show confirmation dialog: {ex.Message}");
				throw;
			}

			if (!confirmed)
			{
				return;
			}

			IsDeletingData = true;
			DeleteCurrentAction = "Deleting all data...";
			DeleteProgress = 0;
			_statusMessage = string.Empty;

			var progress = new Progress<(string action, int progress)>(update =>
			{
				DeleteCurrentAction = update.action;
				DeleteProgress = update.progress;
				progressRenderThrottler.Report(); // Coalesced UI update (at most once per ~250 ms)
			});

			try
			{
				await PortfolioClient.DeleteAllData(progress);

				// Reset the global sync state (LocalDataReady=false, phase Idle) and clear the
				// persisted last-sync marker through the orchestrator.
				await SyncOrchestrator.NotifyDataDeletedAsync();

				// Reload dashboard data to refresh the UI
				await LoadDashboardDataAsync();

				_statusMessage = "All data has been successfully deleted.";
				_isError = false;
			}
			catch (Exception ex)
			{
				_statusMessage = $"Delete failed: {ex.Message}";
				_isError = true;
			}
			finally
			{
				IsDeletingData = false;
				DeleteCurrentAction = "Idle";
				DeleteProgress = 0;

				// Flush the final state so the last progress update is never lost.
				await InvokeAsync(StateHasChanged);
			}
		}

		private string GetTimeSinceLastSync()
		{
			if (!LastSyncTime.HasValue)
			{
				return string.Empty;
			}

			var timeSince = DateTime.UtcNow - LastSyncTime.Value;

			if (timeSince.TotalMinutes < 1)
			{
				return "just now";
			}
			else if (timeSince.TotalHours < 1)
			{
				return $"{(int)timeSince.TotalMinutes} minute{((int)timeSince.TotalMinutes != 1 ? "s" : "")} ago";
			}
			else if (timeSince.TotalDays < 1)
			{
				return $"{(int)timeSince.TotalHours} hour{((int)timeSince.TotalHours != 1 ? "s" : "")} ago";
			}
			else
			{
				return $"{(int)timeSince.TotalDays} day{((int)timeSince.TotalDays != 1 ? "s" : "")} ago";
			}
		}

		private int GetDaysSinceLastSync()
		{
			if (!LastSyncTime.HasValue)
			{
				return int.MaxValue;
			}

			return (int)(DateTime.UtcNow - LastSyncTime.Value).TotalDays;
		}

		private string GetSyncButtonText()
		{
			if (IsSyncing)
				return "Syncing...";

			if (!LastSyncTime.HasValue)
				return "Start Initial Sync";

			var daysSince = GetDaysSinceLastSync();
			return daysSince <= 7 ? "Quick Sync" : "Start Sync";
		}

		private async Task LoadDashboardDataAsync()
		{
			// A sync run rewrites the local database (a full sync clears the tables before inserting
			// replacement chunks; a partial sync deletes rows since the last sync). Reading the
			// SQLite tables while that is in flight can capture a cleared or partially repopulated
			// snapshot, so defer KPI loading until the run finishes — the SyncStateService event
			// handler refreshes the dashboard on completion. The sync controls live outside this
			// method and stay available during the run.
			if (SyncState.IsSyncing)
			{
				return;
			}

			try
			{
				Holdings = await HoldingsDataService.GetHoldingsAsync();
				if (Holdings.Count > 0)
				{
					HasDashboardData = true;
					HoldingCount = Holdings.Count;
					PortfolioCurrency = Holdings[0].Currency;
					TotalPortfolioValue = Holdings.Sum(h => h.CurrentValue.Amount);
					TotalInvested = Holdings.Sum(h => h.AveragePrice.Amount * h.Quantity);
					TotalGainLoss = TotalPortfolioValue - TotalInvested;
					TotalGainLossPercentage = TotalInvested == 0 ? 0 : TotalGainLoss / TotalInvested * 100;
					BestPerformer = Holdings.OrderByDescending(h => h.GainLossPercentage).First();
					WorstPerformer = Holdings.OrderBy(h => h.GainLossPercentage).First();
				}
				else
				{
					HasDashboardData = false;
				}
			}
			catch
			{
				HasDashboardData = false;
			}

			try
			{
				DashboardUpcomingDividends = [.. (await DividendsService.GetDividendsAsync())
					.Where(d =>
						d.ExDate < DateOnly.FromDateTime(DateTime.Today) &&
						d.PaymentDate >= DateOnly.FromDateTime(DateTime.Today))
					.OrderBy(d => d.PaymentDate)];
			}
			catch
			{
				DashboardUpcomingDividends = [];
			}
		}

		protected override async Task OnInitializedAsync()
		{
			// Load version info
			ClientVersion = VersionService.ClientVersion;
			await CheckForUpdates();

			// Load migration status before sync
			try
			{
				MigrationStatus = await Http.GetFromJsonAsync<MigrationStatusViewModel>("/api/version/migration-status");
			}
			catch
			{
				// Ignore migration status errors (API may be unavailable)
			}

			// Last-sync state comes from the global SyncStateService (initialized from localStorage at startup).
			// Capture the readiness baseline for transition detection (see OnSyncStateChanged).
			_mountedLocalDataReady = SyncState.LocalDataReady;
			SyncState.OnChanged += OnSyncStateChanged;

			// Load dashboard KPI data
			await LoadDashboardDataAsync();

			refreshTimer = new Timer(async _ =>
			{
				await InvokeAsync(StateHasChanged);
			}, null, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1));

			// Check for updates every 5 minutes
			versionCheckTimer = new Timer(async _ =>
			{
				await CheckForUpdates();
				await InvokeAsync(StateHasChanged);
			}, null, TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(5));

			IsLoading = false;
		}

		private async Task CheckForUpdates()
		{
			ServerVersion = await VersionService.GetServerVersionAsync() ?? string.Empty;
			IsUpdateAvailable = await VersionService.IsUpdateAvailableAsync();
		}

		protected override async Task OnAfterRenderAsync(bool firstRender)
		{
			if (firstRender)
			{
				try
				{
					mermaidmodule = await JSRuntime.InvokeAsync<IJSObjectReference>("import", "./js/mermaidmodule.js");
					await mermaidmodule.InvokeVoidAsync("Initialize");
					await mermaidmodule.InvokeVoidAsync("Render", "mermaid");
				}
				catch
				{
					// Silently handle if the mermaid module is not available
				}
			}
			else
			{
				try
				{
					if (mermaidmodule != null)
					{
						await mermaidmodule.InvokeVoidAsync("Render", "mermaid");
					}
				}
				catch
				{
					// Silently handle any JS interop errors
				}
			}
		}

		private void OnSyncStateChanged()
		{
			if (SyncState.IsSyncing)
			{
				// A run is in flight: dashboard reads are suppressed (see LoadDashboardDataAsync) and
				// the next terminal transition must be handled once when it finishes.
				_syncTransitionHandled = false;
				_ = InvokeAsync(StateHasChanged);
				return;
			}

			var terminal = SyncState.Phase == SyncPhase.Completed || SyncState.Phase == SyncPhase.Failed;
			var dataDeleted = SyncState.Phase == SyncPhase.Idle && _mountedLocalDataReady && !SyncState.LocalDataReady;

			// Terminal transitions are handled once per run; a deletion is inherently one-shot because
			// the handler clears _mountedLocalDataReady.
			if ((terminal && !_syncTransitionHandled) || dataDeleted)
			{
				_syncTransitionHandled = true;
				_ = HandleSyncTransitionAsync();
			}

			_ = InvokeAsync(StateHasChanged);
		}

		private async Task HandleSyncTransitionAsync()
		{
			if (SyncState.Phase == SyncPhase.Completed || SyncState.Phase == SyncPhase.Failed)
			{
				// The run finished: refresh the KPIs against the now-settled database (reads were
				// suppressed while the tables were being rewritten). After a failed run the local
				// database may be empty or partial, so the refreshed snapshot is shown next to the
				// failure status rather than trusted as complete.
				await LoadDashboardDataAsync();
			}

			// Home is deliberately NOT wrapped in DataReadinessGuard (it hosts the sync UI), so the
			// ungated path must trigger the same app-wide reload the guard uses after a sync whenever
			// LocalDataReady transitions — in BOTH directions:
			//  - sync completed while the app booted without local data → the sticky DataScopeSelector
			//    pinned every decorated service to Server; without the reload the app keeps serving
			//    HTTP data and fails offline despite LocalDataReady=true;
			//  - local data deleted → the selector would stay pinned to Local and read the deleted
			//    database while the guard advertises server data.
			// The reload recreates the container so the scope is re-decided (same forceBlazorReload
			// path as DataReadinessGuard; after a successful reload the app restarts anyway).
			var becameReady = SyncState.Phase == SyncPhase.Completed && !_mountedLocalDataReady;
			var readinessLost = _mountedLocalDataReady && !SyncState.LocalDataReady && SyncState.Phase == SyncPhase.Idle;

			if (becameReady || readinessLost)
			{
				_mountedLocalDataReady = false; // one-shot: the transition is handled
				await ForceReloadForScopeTransitionAsync();
			}

			await InvokeAsync(StateHasChanged);
		}

		private async Task ForceReloadForScopeTransitionAsync()
		{
			try
			{
				await JSRuntime.InvokeVoidAsync("forceBlazorReload");
			}
			catch (Exception ex) when (ex is not OperationCanceledException)
			{
				// Best effort: keep the page usable with the refreshed KPI snapshot. The dashboard
				// was refreshed above, so the user still sees the best data available for the
				// current scope; navigating away and back does not re-decide the sticky scope, but
				// the next full app restart will.
				Console.WriteLine($"Failed to force Blazor reload after a data-readiness transition: {ex.Message}");
			}
		}

		public void Dispose()
		{
			SyncState.OnChanged -= OnSyncStateChanged;
			mermaidmodule?.DisposeAsync();
			refreshTimer?.Dispose();
			versionCheckTimer?.Dispose();
			_progressRenderThrottler?.Dispose();
		}
	}
}