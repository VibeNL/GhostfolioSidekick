using GhostfolioSidekick.PortfolioViewer.WASM.Data.Services;
using GhostfolioSidekick.PortfolioViewer.WASM.Models;
using GhostfolioSidekick.PortfolioViewer.WASM.Services;
using Microsoft.AspNetCore.Components;

namespace GhostfolioSidekick.PortfolioViewer.WASM.Layout
{
	public partial class MainLayout : LayoutComponentBase, IDisposable
	{
		[Inject] private NavigationManager Navigation { get; set; } = default!;
		[Inject] private ITransactionService TransactionService { get; set; } = default!;
		[Inject] private SyncStateService SyncState { get; set; } = default!;
		[Inject] private SyncOrchestrator SyncOrchestrator { get; set; } = default!;

		private bool ShowSyncCompleted;
		private DateTime _lastSeenCompletion;
		private Timer? _completionFlashTimer;

		protected FilterState FilterStateInstance { get; set; } = new();
		private List<string>? _cachedTransactionTypes;

		// Determine which filters to show based on current page
		private bool ShouldShowFilters => ShouldShowDateFilters || ShouldShowAccountFilters || ShouldShowSymbolFilter || ShouldShowTransactionTypeFilter || ShouldShowSearchFilter;
		private bool ShouldShowDateFilters => CurrentPageSupportsFilters && (IsTimeSeriesPage || IsHoldingDetailPage || IsTransactionsPage || IsAccountsPage || IsDividendsPage || IsTopMoversPage);
		private bool ShouldShowAccountFilters => CurrentPageSupportsFilters && (IsTimeSeriesPage || IsTransactionsPage || IsHoldingsPage || IsTopMoversPage);
		private bool ShouldShowSymbolFilter => CurrentPageSupportsFilters && IsTransactionsPage;
		private bool ShouldShowTransactionTypeFilter => CurrentPageSupportsFilters && IsTransactionsPage;
		private bool ShouldShowSearchFilter => CurrentPageSupportsFilters && IsTransactionsPage;

		private bool CurrentPageSupportsFilters => IsTimeSeriesPage || IsHoldingDetailPage || IsHoldingsPage || IsTransactionsPage || IsAccountsPage || IsDividendsPage || IsTopMoversPage;
		private bool IsTimeSeriesPage => Navigation.Uri.Contains("/portfolio-timeseries");
		private bool IsHoldingDetailPage => Navigation.Uri.Contains("/holding/");
		private bool IsHoldingsPage => Navigation.Uri.Contains("/holdings");
		private bool IsTransactionsPage => Navigation.Uri.Contains("/transactions");
		private bool IsAccountsPage => Navigation.Uri.Contains("/accounts");
		private bool IsDividendsPage => Navigation.Uri.Contains("/dividends");
		private bool IsTopMoversPage => Navigation.Uri.Contains("/top-movers");

		// Get transaction types for filtering
		private List<string>? TransactionTypes => IsTransactionsPage ? _cachedTransactionTypes : null;

		protected override async Task OnInitializedAsync()
		{
			// Subscribe to navigation changes
			Navigation.LocationChanged += OnLocationChanged;

			// Subscribe to the global sync state for the sync indicator + not-synced banner
			SyncState.OnChanged += OnSyncStateChanged;

			// Load transaction types for filtering
			if (IsTransactionsPage && _cachedTransactionTypes == null)
			{
				await LoadTransactionTypesAsync();
			}
		}

		private void OnSyncStateChanged()
		{
			_ = InvokeAsync(() =>
			{
				// Briefly flash "Sync completed" after a successful run.
				var completedAt = SyncState.LastSyncCompletedAt;
				if (SyncState.Phase == SyncPhase.Completed && completedAt.HasValue && completedAt != _lastSeenCompletion)
				{
					_lastSeenCompletion = completedAt.Value;
					ShowSyncCompleted = true;
					_completionFlashTimer?.Dispose();
					_completionFlashTimer = new Timer(state => _ = InvokeAsync(() =>
					{
						ShowSyncCompleted = false;
						StateHasChanged();
					}), null, TimeSpan.FromSeconds(4), Timeout.InfiniteTimeSpan);
				}

				StateHasChanged();
			});
		}

		private Task SyncNowAsync()
		{
			return SyncOrchestrator.StartSyncAsync();
		}

		private void NavigateToHome()
		{
			Navigation.NavigateTo("/");
		}

		private void DismissBanner()
		{
			SyncState.DismissBanner();
		}

		private async void OnLocationChanged(object? sender, Microsoft.AspNetCore.Components.Routing.LocationChangedEventArgs e)
		{
			// Load transaction types if navigating to transactions page
			if (IsTransactionsPage && _cachedTransactionTypes == null)
			{
				await LoadTransactionTypesAsync();
			}

			// Trigger re-render when location changes to update filter visibility
			await InvokeAsync(StateHasChanged);
		}

		private async Task LoadTransactionTypesAsync()
		{
			try
			{
				_cachedTransactionTypes = await TransactionService.GetTransactionTypesAsync();
			}
			catch (Exception)
			{
				// Fallback to static types if service call fails
				_cachedTransactionTypes =
				[
					"Buy", "Sell", "Dividend", "Deposit", "Withdrawal",
					"Fee", "Interest", "Receive", "Send", "Staking Reward", "Gift"
				];
			}
			StateHasChanged();
		}

		public void Dispose()
		{
			Navigation.LocationChanged -= OnLocationChanged;
			SyncState.OnChanged -= OnSyncStateChanged;
			_completionFlashTimer?.Dispose();
		}
	}
}
