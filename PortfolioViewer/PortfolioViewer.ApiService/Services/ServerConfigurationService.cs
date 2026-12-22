using GhostfolioSidekick.Configuration;
using GhostfolioSidekick.Model;
using GhostfolioSidekick.PortfolioViewer.WASM.Data.Services;

namespace GhostfolioSidekick.PortfolioViewer.ApiService.Services
{
	/// <summary>
	/// Server-side implementation of IServerConfigurationService: reads the primary currency from the
	/// importer configuration, mirroring ConfigurationController's EUR default. The WASM.Data services read
	/// PrimaryCurrency from this, so it must be registered BEFORE any data service resolves — otherwise
	/// computed values come out in the wrong currency. Registered as a singleton (depends only on the
	/// singleton IApplicationSettings, so no captive-dependency issue).
	/// </summary>
	public class ServerConfigurationService(IApplicationSettings applicationSettings) : IServerConfigurationService
	{
		public Currency PrimaryCurrency => ResolvePrimaryCurrency();

		public Task<Currency> GetPrimaryCurrencyAsync() => Task.FromResult(PrimaryCurrency);

		private Currency ResolvePrimaryCurrency()
		{
			var primaryCurrencySymbol = applicationSettings.ConfigurationInstance?.Settings?.PrimaryCurrency;

			if (string.IsNullOrWhiteSpace(primaryCurrencySymbol))
			{
				primaryCurrencySymbol = "EUR"; // Default fallback, mirroring ConfigurationController
			}

			return Currency.GetCurrency(primaryCurrencySymbol);
		}
	}
}