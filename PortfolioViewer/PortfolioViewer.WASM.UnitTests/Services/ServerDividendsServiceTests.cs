using System.Net;
using System.Text;
using AwesomeAssertions;
using GhostfolioSidekick.PortfolioViewer.WASM.Services.ServerData;

namespace GhostfolioSidekick.PortfolioViewer.WASM.UnitTests.Services
{
	/// <summary>
	/// Tests for the HTTP dividends client against the /api/data contract: the route must carry start/end
	/// query params only when provided, and a null JSON body must map to an empty list.
	/// </summary>
	public class ServerDividendsServiceTests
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
		public async Task GetDividends_WithoutDates_ShouldRequestPlainRoute()
		{
			var handler = new StubHttpMessageHandler(_ => Json("[]"));
			using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://test/") };
			var cut = new ServerDividendsService(httpClient);

			var dividends = await cut.GetDividendsAsync();

			handler.Requests.Should().ContainSingle();
			handler.Requests[0].RequestUri!.ToString().Should().Be("http://test/api/data/dividends");
			dividends.Should().BeEmpty();
		}

		[Fact]
		public async Task GetDividends_WithDateRange_ShouldAppendQuery_AndMapRows()
		{
			var handler = new StubHttpMessageHandler(_ => Json(
				"""[{"symbol": "MSFT", "companyName": "Microsoft", "exDate": "2026-01-02", "paymentDate": "2026-01-09"}]"""));
			using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://test/") };
			var cut = new ServerDividendsService(httpClient);

			var dividends = await cut.GetDividendsAsync(new DateOnly(2026, 1, 1), new DateOnly(2026, 1, 31));

			handler.Requests.Should().ContainSingle();
			handler.Requests[0].RequestUri!.ToString().Should().Be("http://test/api/data/dividends?start=2026-01-01&end=2026-01-31");

			var row = dividends.Should().ContainSingle().Subject;
			row.Symbol.Should().Be("MSFT");
			row.CompanyName.Should().Be("Microsoft");
			row.ExDate.Should().Be(new DateOnly(2026, 1, 2));
			row.PaymentDate.Should().Be(new DateOnly(2026, 1, 9));
		}

		[Fact]
		public async Task GetDividends_NullBody_ShouldReturnEmptyList()
		{
			// A JSON "null" body deserializes to null — the ?? [] guard must map it to an empty list.
			var handler = new StubHttpMessageHandler(_ => Json("null"));
			using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://test/") };
			var cut = new ServerDividendsService(httpClient);

			var dividends = await cut.GetDividendsAsync();

			dividends.Should().BeEmpty();
		}
	}
}