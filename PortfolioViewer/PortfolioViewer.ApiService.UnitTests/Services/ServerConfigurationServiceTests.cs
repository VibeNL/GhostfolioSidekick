using AwesomeAssertions;
using GhostfolioSidekick.Configuration;
using GhostfolioSidekick.Model;
using GhostfolioSidekick.PortfolioViewer.ApiService.Services;
using Moq;
using Xunit.v3;

namespace GhostfolioSidekick.PortfolioViewer.ApiService.UnitTests.Services
{
	/// <summary>
	/// Tests for the server-side IServerConfigurationService: the primary currency comes from the
	/// importer configuration and mirrors ConfigurationController's EUR default.
	/// </summary>
	public class ServerConfigurationServiceTests
	{
		private static ServerConfigurationService CreateService(string? primaryCurrency, bool nullConfigurationInstance = false)
		{
			var mockApplicationSettings = new Mock<IApplicationSettings>();
			if (nullConfigurationInstance)
			{
				_ = mockApplicationSettings.Setup(x => x.ConfigurationInstance).Returns((ConfigurationInstance)null!);
			}
			else
			{
				_ = mockApplicationSettings.Setup(x => x.ConfigurationInstance).Returns(new ConfigurationInstance
				{
					Settings = new Settings
					{
						DataProviderPreference = "YAHOO",
						PrimaryCurrency = primaryCurrency!,
					},
				});
			}

			return new ServerConfigurationService(mockApplicationSettings.Object);
		}

		[Theory]
		[InlineData("USD")]
		[InlineData("GBP")]
		[InlineData("CHF")]
		public void PrimaryCurrency_WithConfiguredCurrency_ReturnsIt(string currencySymbol)
		{
			var service = CreateService(currencySymbol);

			service.PrimaryCurrency.Symbol.Should().Be(currencySymbol);
		}

		[Fact]
		public void PrimaryCurrency_WithKnownCurrency_ReturnsTheCanonicalInstance()
		{
			var service = CreateService("EUR");

			service.PrimaryCurrency.Should().Be(Currency.EUR);
		}

		[Fact]
		public void PrimaryCurrency_WithNullConfigurationInstance_ReturnsEurDefault()
		{
			var service = CreateService(null, nullConfigurationInstance: true);

			service.PrimaryCurrency.Symbol.Should().Be("EUR");
		}

		[Theory]
		[InlineData("")]
		[InlineData("   ")]
		public void PrimaryCurrency_WithEmptyOrNullSettingsValue_ReturnsEurDefault(string primaryCurrency)
		{
			var service = CreateService(primaryCurrency);

			service.PrimaryCurrency.Symbol.Should().Be("EUR");
		}

		[Fact]
		public async Task GetPrimaryCurrencyAsync_ReturnsTheSameCurrencyAsTheProperty()
		{
			var service = CreateService("USD");

			var currency = await service.GetPrimaryCurrencyAsync();

			currency.Symbol.Should().Be("USD");
			currency.Should().Be(service.PrimaryCurrency);
		}
	}
}