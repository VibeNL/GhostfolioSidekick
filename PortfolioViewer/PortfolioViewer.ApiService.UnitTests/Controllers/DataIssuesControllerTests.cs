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
	/// Unit tests for the data-issues controller: thin pass-through of the activities-without-holdings
	/// list (zero domain logic — the WASM client maps the payload).
	/// </summary>
	public class DataIssuesControllerTests
	{
		private readonly Mock<IDataIssuesService> _dataIssuesService = new();

		private DataIssuesController CreateController() => new(_dataIssuesService.Object);

		[Fact]
		public async Task GetDataIssues_PassesThroughTheIssues()
		{
			var issues = new List<DataIssueDisplayModel>();
			_ = _dataIssuesService.Setup(x => x.GetActivitiesWithoutHoldingsAsync(It.IsAny<CancellationToken>()))
				.ReturnsAsync(issues);

			var response = await CreateController().GetDataIssues(TestContext.Current.CancellationToken);

			var ok = response.Should().BeOfType<OkObjectResult>().Subject;
			ok.Value.Should().BeSameAs(issues);
		}
	}
}