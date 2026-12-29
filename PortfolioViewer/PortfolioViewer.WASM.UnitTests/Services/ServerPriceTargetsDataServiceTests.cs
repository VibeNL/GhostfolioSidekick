using System.Net;
using AwesomeAssertions;
using GhostfolioSidekick.PortfolioViewer.WASM.Services.ServerData;

namespace GhostfolioSidekick.PortfolioViewer.WASM.UnitTests.Services
{
	/// <summary>
	/// Wire-contract tests for the price-targets client. A missing price target arrives as HTTP 204
	/// No Content with an EMPTY body (the server renders Ok(null) as 204), which must map to null
	/// without attempting JSON deserialization.
	/// </summary>
	public class ServerPriceTargetsDataServiceTests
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

		[Fact]
		public async Task GetPriceTargetForSymbol_MissingSymbol_ShouldReturnNull_OnNoContentResponse()
		{
			// The real server response for a missing price target is 204 No Content with an EMPTY body —
			// deserializing JSON from it would throw JsonException.
			var handler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.NoContent));
			using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://test/") };
			var cut = new ServerPriceTargetsService(httpClient);

			var target = await cut.GetPriceTargetForSymbolAsync("TSLA", TestContext.Current.CancellationToken);

			target.Should().BeNull();
			handler.Requests[0].RequestUri!.ToString().Should().Be("http://test/api/data/price-targets/TSLA");
		}

		[Fact]
		public async Task GetPriceTargetForSymbol_ServerError_ShouldThrowHttpRequestException()
		{
			// A non-2xx response must surface as HttpRequestException (consistent with the
			// GetFromJsonAsync-based methods), not as a JsonException from the error body.
			var handler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError));
			using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://test/") };
			var cut = new ServerPriceTargetsService(httpClient);

			var act = () => cut.GetPriceTargetForSymbolAsync("TSLA", TestContext.Current.CancellationToken);
			await act.Should().ThrowAsync<HttpRequestException>();
		}
	}
}