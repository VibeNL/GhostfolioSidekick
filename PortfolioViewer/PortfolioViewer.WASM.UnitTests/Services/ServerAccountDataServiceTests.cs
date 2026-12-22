using System.Net;
using System.Text;
using AwesomeAssertions;
using GhostfolioSidekick.PortfolioViewer.WASM.Services.ServerData;

namespace GhostfolioSidekick.PortfolioViewer.WASM.UnitTests.Services
{
	/// <summary>
	/// Tests for the HTTP account client against the /api/data contract: the request URL must match the
	/// server route (including the symbolFilter query key) and AccountDto responses must map back to the
	/// display fields the pages need (Id, Name, Comment, Platform name). A missing account deserializes
	/// from the JSON null body the server sends.
	/// </summary>
	public class ServerAccountDataServiceTests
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
		public async Task GetAccounts_ShouldRequestFilteredRoute_AndMapAccountDtoToDisplayFields()
		{
			var handler = new StubHttpMessageHandler(_ => Json(
				"""[{"id": 1, "name": "Broker A", "comment": "main account", "platformName": "Platform X"}]"""));
			using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://test/") };
			var cut = new ServerAccountDataService(httpClient);

			var accounts = await cut.GetAccountsAsync("MSFT", TestContext.Current.CancellationToken);

			handler.Requests.Should().ContainSingle();
			handler.Requests[0].RequestUri!.ToString().Should().Be("http://test/api/data/accounts?symbolFilter=MSFT");

			var account = accounts.Should().ContainSingle().Subject;
			account.Id.Should().Be(1);
			account.Name.Should().Be("Broker A");
			account.Comment.Should().Be("main account");
			account.Platform!.Name.Should().Be("Platform X");
		}

		[Fact]
		public async Task GetAccountById_MissingAccount_ShouldReturnNull()
		{
			var handler = new StubHttpMessageHandler(_ => Json("null"));
			using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://test/") };
			var cut = new ServerAccountDataService(httpClient);

			var account = await cut.GetAccountByIdAsync(99);

			account.Should().BeNull();
			handler.Requests[0].RequestUri!.ToString().Should().Be("http://test/api/data/accounts/99");
		}

		[Fact]
		public async Task GetAccountById_ShouldMapPlatformName_WhenAbsent()
		{
			var handler = new StubHttpMessageHandler(_ => Json("""{"id": 2, "name": "Broker B", "comment": null, "platformName": null}"""));
			using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://test/") };
			var cut = new ServerAccountDataService(httpClient);

			var account = await cut.GetAccountByIdAsync(2);

			account.Should().NotBeNull();
			account!.Platform.Should().BeNull("no platform name on the wire means no platform entity");
			account.Comment.Should().BeNull();
		}
	}
}