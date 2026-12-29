using System.Net;
using System.Text;
using AwesomeAssertions;
using GhostfolioSidekick.PortfolioViewer.WASM.Data.Models;
using GhostfolioSidekick.PortfolioViewer.WASM.Services.ServerData;

namespace GhostfolioSidekick.PortfolioViewer.WASM.UnitTests.Services
{
	/// <summary>
	/// Wire-contract tests for the holdings client's bulk price history: symbols must be sent as repeated
	/// "symbols" query keys (matching the server's [FromQuery] string[]? binding) alongside the date range.
	/// A missing holding arrives as HTTP 204 No Content with an EMPTY body (MVC renders Ok(null) as 204),
	/// which must map to null without attempting JSON deserialization.
	/// </summary>
	public class ServerHoldingsDataServiceTests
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
		public async Task GetHolding_MissingHolding_ShouldReturnNull_OnNoContentResponse()
		{
			// The real server response for a missing holding is 204 No Content with an EMPTY body —
			// deserializing JSON from it would throw JsonException.
			var handler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.NoContent));
			using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://test/") };
			var cut = new ServerHoldingsDataService(httpClient);

			var holding = await cut.GetHoldingAsync("MSFT", TestContext.Current.CancellationToken);

			holding.Should().BeNull();
			handler.Requests[0].RequestUri!.ToString().Should().Be("http://test/api/data/holdings/MSFT");
		}

		[Fact]
		public async Task GetHolding_ServerError_ShouldThrowHttpRequestException()
		{
			// A non-2xx response must surface as HttpRequestException (consistent with the
			// GetFromJsonAsync-based methods), not as a JsonException from the error body.
			var handler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError));
			using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://test/") };
			var cut = new ServerHoldingsDataService(httpClient);

			var act = () => cut.GetHoldingAsync("MSFT", TestContext.Current.CancellationToken);
			await act.Should().ThrowAsync<HttpRequestException>();
		}

		[Fact]
		public async Task GetHoldingPriceHistoryBulk_ShouldRepeatSymbolsQueryKeys()
		{
			var handler = new StubHttpMessageHandler(_ => Json("""{"MSFT": [], "AAPL": []}"""));
			using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://test/") };
			var cut = new ServerHoldingsDataService(httpClient);

			Dictionary<string, List<HoldingPriceHistoryPoint>> result = await cut.GetHoldingPriceHistoryBulkAsync(
				["MSFT", "AAPL"],
				new DateOnly(2024, 1, 1),
				new DateOnly(2024, 3, 31),
				TestContext.Current.CancellationToken);

			handler.Requests.Should().ContainSingle();
			handler.Requests[0].RequestUri!.Query.Should().Be("?symbols=MSFT&symbols=AAPL&start=2024-01-01&end=2024-03-31");

			result.Keys.Should().BeEquivalentTo(["MSFT", "AAPL"]);
		}

		[Fact]
		public async Task GetHoldingPriceHistoryBulk_WithNoSymbols_ShouldSendOnlyDateRange()
		{
			var handler = new StubHttpMessageHandler(_ => Json("{}"));
			using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://test/") };
			var cut = new ServerHoldingsDataService(httpClient);

			var result = await cut.GetHoldingPriceHistoryBulkAsync(
				[],
				new DateOnly(2024, 1, 1),
				new DateOnly(2024, 3, 31),
				TestContext.Current.CancellationToken);

			handler.Requests.Should().ContainSingle();
			handler.Requests[0].RequestUri!.Query.Should().Be("?start=2024-01-01&end=2024-03-31");
			result.Should().BeEmpty();
		}
	}
}