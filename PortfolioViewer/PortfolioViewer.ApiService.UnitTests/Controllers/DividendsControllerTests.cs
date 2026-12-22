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
	/// Unit tests for the dividends controller: thin pass-through behaviour over IDividendsService.
	/// </summary>
	public class DividendsControllerTests
	{
		private readonly Mock<IDividendsService> _dividendsService = new();

		private DividendsController CreateController() => new(_dividendsService.Object);

		[Fact]
		public async Task GetDividends_PassesOptionalDateRange()
		{
			var dividends = new List<DividendModel>();
			_ = _dividendsService.Setup(x => x.GetDividendsAsync(new DateOnly(2026, 1, 1), new DateOnly(2026, 12, 31)))
				.ReturnsAsync(dividends);

			var result = await CreateController().GetDividends(new DateOnly(2026, 1, 1), new DateOnly(2026, 12, 31));

			var ok = result.Should().BeOfType<OkObjectResult>().Subject;
			ok.Value.Should().BeSameAs(dividends);
		}
	}
}