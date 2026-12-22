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
	/// </summary>
	public class ServerHoldingsDataServiceTests
	{
		private sealed class StubHttpMessageHandler(string json) : HttpMessageHandler
		{
			public List<HttpRequestMessage> Requests { get; } = [];

			protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
			{
				Requests.Add(request);
				return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
				{
					Content = new StringContent(json, Encoding.UTF8, "application/json"),
				});
			}
		}

		[Fact]
		public async Task GetHoldingPriceHistoryBulk_ShouldRepeatSymbolsQueryKeys()
		{
			var handler = new StubHttpMessageHandler("""{"MSFT": [], "AAPL": []}""");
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
			var handler = new StubHttpMessageHandler("{}");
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