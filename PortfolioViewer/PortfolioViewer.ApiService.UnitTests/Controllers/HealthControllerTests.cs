using System.Text.Json;
using AwesomeAssertions;
using GhostfolioSidekick.PortfolioViewer.ApiService.Controllers;
using Microsoft.AspNetCore.Mvc;
using Xunit.v3;

namespace GhostfolioSidekick.PortfolioViewer.ApiService.UnitTests.Controllers
{
	/// <summary>
	/// Unit tests for the health probe controller: the cheap availability response the client relies on.
	/// Dependency-free by design — no DB access, no mocked services.
	/// </summary>
	public class HealthControllerTests
	{
		[Fact]
		public void Health_ReturnsOkWithStatus()
		{
			var result = new HealthController().Health();

			var ok = result.Should().BeOfType<OkObjectResult>().Subject;
			var json = JsonSerializer.Serialize(ok.Value);
			json.Should().Contain("\"status\"");
			json.Should().Contain("ok");
		}
	}
}