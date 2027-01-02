using GhostfolioSidekick.PortfolioViewer.WASM.Data.Models;
using GhostfolioSidekick.PortfolioViewer.WASM.Data.Services;
using GhostfolioSidekick.PortfolioViewer.WASM.Models;
using GhostfolioSidekick.PortfolioViewer.WASM.Services;
using Microsoft.AspNetCore.Components;
using Plotly.Blazor;
using Plotly.Blazor.Traces;
using System.ComponentModel;
using System.Globalization;

namespace GhostfolioSidekick.PortfolioViewer.WASM.Pages
{
	public partial class HoldingDetail : IDisposable
	{
		[Parameter]
		public string Symbol { get; set; } = string.Empty;

		[Inject]
		private IHoldingsDataService? HoldingsDataService { get; set; }

		[Inject]
		private ITestContextService? TestContextService { get; set; }

		[Inject]
		private IHoldingIdentifierMappingService? _holdingIdentifierMappingService { get; set; }

		[Inject]
		private NavigationManager? _navigationManager { get; set; }

		[CascadingParameter]
		private FilterState FilterState { get; set; } = new();

		private FilterState? PreviousFilterState { get; set; }

		// State
		private bool IsLoading { get; set; } = true;
		private bool HasError { get; set; }
		private string ErrorMessage { get; set; } = string.Empty;

		// Data
		private HoldingDisplayModel? HoldingInfo { get; set; }
		private List<HoldingPriceHistoryPoint> PriceHistory { get; set; } = [];

		// Plotly chart
		private Config plotConfig = new();
		private Plotly.Blazor.Layout plotLayout = new();
		private IList<ITrace> plotData = [];

        protected override async Task OnParametersSetAsync()
		{
			// Check if filter state has changed
			// Subscribe to new filter state
			if (FilterState != null)
			{
				FilterState.PropertyChanged += OnFilterStateChanged;
			}

			if (!string.IsNullOrEmpty(Symbol))
			{
				// Canonicalize symbol using mapping service. Identifier mappings are local-only (no server
				// route): in server mode the lookup misses and the page proceeds with the raw symbol —
				// optional redirection, not primary content, so the page stays out of LocalOnly gating.
				if (_holdingIdentifierMappingService != null)
				{
					var mapping = await _holdingIdentifierMappingService.GetHoldingIdentifierMappingAsync(Symbol);
					if (mapping != null && !string.Equals(mapping.Symbol, Symbol, StringComparison.OrdinalIgnoreCase))
					{
						// Redirect to canonical symbol if different
						_navigationManager?.NavigateTo($"/holding/{mapping.Symbol}", true);
						return;
					}
				}
				await LoadHoldingDataAsync();
			}
		}

		private async void OnFilterStateChanged(object? sender, PropertyChangedEventArgs e)
		{
			Console.WriteLine($"HoldingDetail OnFilterStateChanged - Property: {e.PropertyName}");

			// React to date changes
			if (e.PropertyName == nameof(FilterState.StartDate) ||
				e.PropertyName == nameof(FilterState.EndDate))
			{
				await LoadHoldingDataAsync();
				StateHasChanged();
			}
		}

		private async Task LoadHoldingDataAsync()
		{
			// Add check to avoid duplicate loading
			if (FilterState.IsEqual(PreviousFilterState))
			{
				return;
			}

			PreviousFilterState = new FilterState(FilterState);

			try
			{
				IsLoading = true;
				HasError = false;
				ErrorMessage = string.Empty;
				StateHasChanged();

				await Task.Yield();

				if (HoldingsDataService == null)
				{
					throw new InvalidOperationException("HoldingsDataService is not initialized.");
				}

				// Load all holdings to find the specific one
				HoldingInfo = await HoldingsDataService.GetHoldingAsync(Symbol);

				if (HoldingInfo != null)
				{
					// Load price history
					await LoadPriceHistoryAsync();
				}
			}
			catch (Exception ex)
			{
				HasError = true;
				ErrorMessage = ex.Message;
			}
			finally
			{
				IsLoading = false;
				StateHasChanged();
			}
		}

		private async Task LoadPriceHistoryAsync()
		{
			try
			{
				if (HoldingsDataService == null || HoldingInfo == null)
					return;

				// Use dates from FilterState instead of local TimeRange
				PriceHistory = await HoldingsDataService.GetHoldingPriceHistoryAsync(
					Symbol,
					FilterState.StartDate,
					FilterState.EndDate);

				await PrepareChartData();

				StateHasChanged();
			}
			catch (Exception ex)
			{
				// Log the error but don't show it as critical - price history might not be available
				Console.WriteLine($"Failed to load price history for {Symbol}: {ex.Message}");
				PriceHistory = [];
			}
		}

		private async Task PrepareChartData()
		{
			if (PriceHistory.Count == 0)
			{
				plotData = [];
				return;
			}

			await Task.Run(() =>
			{
				var dates = PriceHistory.OrderBy(p => p.Date)
					.Select(p => p.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))
					.ToArray();

				// Current market price trace
				var priceTrace = new Scatter
				{
				X = dates,
				Y = [.. PriceHistory.OrderBy(p => p.Date).Select(p => (object)p.Price)],
				Mode = Plotly.Blazor.Traces.ScatterLib.ModeFlag.Lines | Plotly.Blazor.Traces.ScatterLib.ModeFlag.Markers,
					Name = $"Market Price",
					Line = new Plotly.Blazor.Traces.ScatterLib.Line { Color = "#007bff", Width = 2 },
					Marker = new Plotly.Blazor.Traces.ScatterLib.Marker { Color = "#007bff", Size = 4 }
				};

				// Average paid price trace
				var averagePriceTrace = new Scatter
				{
				X = dates,
				Y = [.. PriceHistory.OrderBy(p => p.Date).Select(p => (object)p.AveragePrice)],
				Mode = Plotly.Blazor.Traces.ScatterLib.ModeFlag.Lines | Plotly.Blazor.Traces.ScatterLib.ModeFlag.Markers,
					Name = $"Average Paid Price",
					Line = new Plotly.Blazor.Traces.ScatterLib.Line { Color = "#28a745", Width = 2 },
					Marker = new Plotly.Blazor.Traces.ScatterLib.Marker { Color = "#28a745", Size = 4 }
				};

				plotData = [priceTrace, averagePriceTrace];

				var currencySymbol = HoldingInfo?.CurrentPrice.Currency.Symbol ?? throw new NotSupportedException("Currency symbol not available");
				var dateRangeText = $"{FilterState.StartDate:yyyy-MM-dd} to {FilterState.EndDate:yyyy-MM-dd}";

				plotLayout = new Plotly.Blazor.Layout
				{
					Title = new Plotly.Blazor.LayoutLib.Title { Text = $"{Symbol} Price History ({dateRangeText})" },
					XAxis =
					[
						new Plotly.Blazor.LayoutLib.XAxis
						{
							Title = new Plotly.Blazor.LayoutLib.XAxisLib.Title { Text = "Date" },
							Type = Plotly.Blazor.LayoutLib.XAxisLib.TypeEnum.Date
						}
					],
					YAxis =
					[
						new Plotly.Blazor.LayoutLib.YAxis
						{
							Title = new Plotly.Blazor.LayoutLib.YAxisLib.Title { Text = $"Price ({currencySymbol})" }
						}
					],
					Margin = new Plotly.Blazor.LayoutLib.Margin { T = 40, L = 60, R = 30, B = 40 },
					AutoSize = true,
					ShowLegend = true,
					Legend =
					[
						new Plotly.Blazor.LayoutLib.Legend
						{
							Orientation = Plotly.Blazor.LayoutLib.LegendLib.OrientationEnum.H
						}
					]
				};

				plotConfig = new Config { Responsive = true };
			});
		}

		public void Dispose()
		{
			if (FilterState != null)
			{
				FilterState.PropertyChanged -= OnFilterStateChanged;
			}
		}
	}
}