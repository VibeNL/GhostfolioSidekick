using System.Net;
using System.Text;
using AwesomeAssertions;
using GhostfolioSidekick.PortfolioViewer.WASM.Services.ServerData;

namespace GhostfolioSidekick.PortfolioViewer.WASM.UnitTests.Services
{
	/// <summary>
	/// Tests for the HTTP data-issues client against the /api/data contract: the request URL must match the
	/// server route (GET /api/data/data-issues) and a null JSON body must map to an empty list.
	/// </summary>
	public class ServerDataIssuesServiceTests
	{
		private sealed class StubHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
		{
			public List<HttpRequestMessage> Requests { get; } = [];

			protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
			{
				Requests.Add(request);
				return Task.FromResult(responder(request));
			}
		}

		private static HttpResponseMessage Json(string payload)
			=> new HttpResponseMessage(HttpStatusCode.OK)
			{
				Content = new StringContent(payload, Encoding.UTF8, "application/json"),
			};

		[Fact]
		public async Task GetActivitiesWithoutHoldings_ShouldRequestDataIssuesRoute_AndMapRows()
		{
			var handler = new StubHttpMessageHandler(_ => Json(
				"""[{"id": 1, "issueType": "missing-holding", "description": "Activity without holdings", "date": "2026-01-01", "accountName": "Broker"}]"""));
			using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://test/") };
			var cut = new ServerDataIssuesService(httpClient);

			var issues = await cut.GetActivitiesWithoutHoldingsAsync(TestContext.Current.CancellationToken);

			handler.Requests.Should().ContainSingle();
			handler.Requests[0].RequestUri!.ToString().Should().Be("http://test/api/data/data-issues");

			var issue = issues.Should().ContainSingle().Subject;
			issue.Id.Should().Be(1);
			issue.IssueType.Should().Be("missing-holding");
			issue.Description.Should().Be("Activity without holdings");
			issue.AccountName.Should().Be("Broker");
		}

		[Fact]
		public async Task GetActivitiesWithoutHoldings_NullBody_ShouldReturnEmptyList()
		{
			// A JSON "null" body deserializes to null — the ?? [] guard must map it to an empty list.
			var handler = new StubHttpMessageHandler(_ => Json("null"));
			using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://test/") };
			var cut = new ServerDataIssuesService(httpClient);

			var issues = await cut.GetActivitiesWithoutHoldingsAsync(TestContext.Current.CancellationToken);

			issues.Should().BeEmpty();
		}
	}
}