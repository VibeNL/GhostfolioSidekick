using AwesomeAssertions;
using GhostfolioSidekick.PortfolioViewer.ApiService.Controllers;
using GhostfolioSidekick.PortfolioViewer.WASM.Data.Models;
using GhostfolioSidekick.PortfolioViewer.WASM.Data.Services;
using Microsoft.AspNetCore.Mvc;
using Moq;
using Xunit.v3;

namespace GhostfolioSidekick.PortfolioViewer.ApiService.UnitTests.Controllers
{
	/// <summary>
	/// Unit tests for the price-targets controller: thin pass-through behaviour over IPriceTargetsService.
	/// </summary>
	public class PriceTargetsControllerTests
	{
		private readonly Mock<IPriceTargetsService> _priceTargetsService = new();

		private PriceTargetsController CreateController() => new(_priceTargetsService.Object);

		[Fact]
		public async Task GetPriceTargets_ReturnsServiceResultUnchanged()
		{
			var targets = new List<PriceTargetDisplayModel>();
			_ = _priceTargetsService.Setup(x => x.GetPriceTargetsAsync(It.IsAny<CancellationToken>()))
				.ReturnsAsync(targets);

			var result = await CreateController().GetPriceTargets(TestContext.Current.CancellationToken);

			var ok = result.Should().BeOfType<OkObjectResult>().Subject;
			ok.Value.Should().BeSameAs(targets);
		}

		[Fact]
		public async Task GetPriceTargetForSymbol_MissingSymbol_ReturnsOkWithNullValue()
		{
			_ = _priceTargetsService.Setup(x => x.GetPriceTargetForSymbolAsync("NOPE", It.IsAny<CancellationToken>()))
				.ReturnsAsync((PriceTargetDisplayModel?)null);

			var result = await CreateController().GetPriceTargetForSymbol("NOPE", TestContext.Current.CancellationToken);

			var ok = result.Should().BeOfType<OkObjectResult>().Subject;
			ok.Value.Should().BeNull();
		}

		[Fact]
		public async Task GetHoldingsPriceTargets_ReturnsServiceResultUnchanged()
		{
			var joined = new List<HoldingPriceTargetDisplayModel>();
			_ = _priceTargetsService.Setup(x => x.GetHoldingsPriceTargetsAsync(It.IsAny<CancellationToken>()))
				.ReturnsAsync(joined);

			var result = await CreateController().GetHoldingsPriceTargets(TestContext.Current.CancellationToken);

			var ok = result.Should().BeOfType<OkObjectResult>().Subject;
			ok.Value.Should().BeSameAs(joined);
		}
	}
}