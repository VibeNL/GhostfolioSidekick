using AwesomeAssertions;
using GhostfolioSidekick.Model;
using GhostfolioSidekick.PortfolioViewer.ApiService.Controllers;
using GhostfolioSidekick.PortfolioViewer.WASM.Data.Models;
using GhostfolioSidekick.PortfolioViewer.WASM.Data.Services;
using Microsoft.AspNetCore.Mvc;
using Moq;
using Xunit.v3;

namespace GhostfolioSidekick.PortfolioViewer.ApiService.UnitTests.Controllers
{
	/// <summary>
	/// Unit tests for the holdings controller: thin pass-through behaviour over IHoldingsDataService.
	/// </summary>
	public class HoldingsControllerTests
	{
		private readonly Mock<IHoldingsDataService> _holdingsDataService = new();

		private HoldingsController CreateController() => new(_holdingsDataService.Object);

		[Fact]
		public async Task GetHoldings_ReturnsServiceResultUnchanged()
		{
			var holdings = new List<HoldingDisplayModel>
			{
				new()
				{
					Name = "Apple",
					Symbols = ["AAPL"],
					CurrentValue = Money.Zero(Currency.EUR),
					AveragePrice = Money.Zero(Currency.EUR),
					CurrentPrice = Money.Zero(Currency.EUR),
					GainLoss = Money.Zero(Currency.EUR),
				},
			};
			_ = _holdingsDataService.Setup(x => x.GetHoldingsAsync(It.IsAny<CancellationToken>()))
				.ReturnsAsync(holdings);

			var result = await CreateController().GetHoldings(TestContext.Current.CancellationToken);

			var ok = result.Should().BeOfType<OkObjectResult>().Subject;
			ok.Value.Should().BeSameAs(holdings);
		}
	}
}