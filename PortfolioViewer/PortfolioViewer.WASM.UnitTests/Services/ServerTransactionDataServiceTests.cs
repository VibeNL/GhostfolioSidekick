using System.Net;
using System.Text;
using System.Web;
using AwesomeAssertions;
using GhostfolioSidekick.Model;
using GhostfolioSidekick.PortfolioViewer.WASM.Data.Models;
using GhostfolioSidekick.PortfolioViewer.WASM.Services.ServerData;

namespace GhostfolioSidekick.PortfolioViewer.WASM.UnitTests.Services
{
	/// <summary>
	/// Wire-contract test for the transaction client: the exact query string must bind to the server's
	/// [FromQuery] TransactionQueryParameters — all filter/sort/page fields present and transaction types
	/// repeated as separate keys (list binding).
	/// </summary>
	public class ServerTransactionDataServiceTests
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
		public async Task GetTransactionsPaginated_ShouldSendEveryQueryField_AndRepeatTransactionTypeKeys()
		{
			var handler = new StubHttpMessageHandler("""{"transactions": [], "totalCount": 0, "pageNumber": 2, "pageSize": 10}""");
			using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://test/") };
			var cut = new ServerTransactionService(httpClient);

			var parameters = new TransactionQueryParameters
			{
				TargetCurrency = Currency.EUR,
				StartDate = new DateOnly(2024, 1, 1),
				EndDate = new DateOnly(2024, 12, 31),
				AccountId = 2,
				Symbol = "MSFT",
				SearchText = "foo bar",
				SortColumn = "Amount",
				SortAscending = false,
				PageNumber = 2,
				PageSize = 10,
				TransactionTypes = ["Dividend", "Buy"],
			};

			var result = await cut.GetTransactionsPaginatedAsync(parameters, TestContext.Current.CancellationToken);

			handler.Requests.Should().ContainSingle();

			// Assert on the DECODED query the server will bind, not the raw Uri string: Uri.ToString()
			// display-normalizes percent-encoding (e.g. %20 renders as a space), which makes exact-string
			// comparisons runtime-fragile. The wire contract is: every field present, searchText decoded
			// correctly, transaction types as repeated keys (list binding).
			var requestUri = handler.Requests[0].RequestUri!;
			requestUri.AbsolutePath.Should().Be("/api/data/transactions");
			var query = HttpUtility.ParseQueryString(requestUri.Query);
			query["targetCurrency"].Should().Be("EUR");
			query["startDate"].Should().Be("2024-01-01");
			query["endDate"].Should().Be("2024-12-31");
			query["accountId"].Should().Be("2");
			query["symbol"].Should().Be("MSFT");
			query["searchText"].Should().Be("foo bar");
			query["sortColumn"].Should().Be("Amount");
			query["sortAscending"].Should().Be("false");
			query["pageNumber"].Should().Be("2");
			query["pageSize"].Should().Be("10");
			query.GetValues("transactionTypes").Should().BeEquivalentTo(["Dividend", "Buy"]);

			result.PageNumber.Should().Be(2);
			result.PageSize.Should().Be(10);
			result.Transactions.Should().BeEmpty();
		}

		[Fact]
		public async Task GetTransactionsPaginated_WithDefaults_ShouldStillSendAllFields()
		{
			var handler = new StubHttpMessageHandler("null");
			using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://test/") };
			var cut = new ServerTransactionService(httpClient);

			// Edge case: defaults only — every field must still be present so the server binds them
			// explicitly instead of relying on its own parameter defaults.
			var result = await cut.GetTransactionsPaginatedAsync(new TransactionQueryParameters(), TestContext.Current.CancellationToken);

			handler.Requests.Should().ContainSingle();
			handler.Requests[0].RequestUri!.Query.Should().Be(
				"?targetCurrency=USD&startDate=0001-01-01&endDate=0001-01-01&accountId=0&symbol=" +
				"&searchText=&sortColumn=Date&sortAscending=true&pageNumber=1&pageSize=25");

			// A null body falls back to an empty result rather than throwing.
			result.Transactions.Should().BeEmpty();
			result.TotalCount.Should().Be(0);
		}
	}
}