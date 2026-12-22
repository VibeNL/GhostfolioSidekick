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
	/// Unit tests for the data-issues controller: thin pass-through behaviour over IDataIssuesService.
	/// </summary>
	public class DataIssuesControllerTests
	{
		private readonly Mock<IDataIssuesService> _dataIssuesService = new();

		private DataIssuesController CreateController() => new(_dataIssuesService.Object);

		[Fact]
		public async Task GetDataIssues_ReturnsServiceResultUnchanged()
		{
			var issues = new List<DataIssueDisplayModel>();
			_ = _dataIssuesService.Setup(x => x.GetActivitiesWithoutHoldingsAsync(It.IsAny<CancellationToken>()))
				.ReturnsAsync(issues);

			var result = await CreateController().GetDataIssues(TestContext.Current.CancellationToken);

			var ok = result.Should().BeOfType<OkObjectResult>().Subject;
			ok.Value.Should().BeSameAs(issues);
		}
	}
}