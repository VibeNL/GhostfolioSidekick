using System.Net;
using AwesomeAssertions;
using GhostfolioSidekick.PortfolioViewer.WASM.Services.ServerData;
using Microsoft.Extensions.Logging;
using Moq;

namespace GhostfolioSidekick.PortfolioViewer.WASM.UnitTests.Services
{
	/// <summary>
	/// Tests for the server data health probe. The readiness gate relies on a plain bool, so any
	/// independent failure (non-success status, transport error, misconfigured client) must be reported
	/// as "not available" rather than surfacing as an exception. The caller's own cancellation is the
	/// one case that must propagate so an aborted circuit does not keep running.
	/// </summary>
	public class ServerDataAvailabilityProbeTests
	{
		private sealed class StubHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
		{
			public List<HttpRequestMessage> Requests { get; } = [];

			protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
			{
				Requests.Add(request);
				cancellationToken.ThrowIfCancellationRequested();
				return Task.FromResult(responder(request));
			}
		}

		private static ServerDataAvailabilityProbe CreateProbe(HttpMessageHandler handler)
		{
			var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://test/") };
			var factory = new Mock<IHttpClientFactory>();
			factory.Setup(f => f.CreateClient(ServerDataClient.ClientName)).Returns(httpClient);
			return new ServerDataAvailabilityProbe(factory.Object, new Mock<ILogger<ServerDataAvailabilityProbe>>().Object);
		}

		[Fact]
		public async Task IsAvailableAsync_ShouldProbeHealthEndpoint_AndReturnTrue_WhenSuccess()
		{
			var handler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK));
			var cut = CreateProbe(handler);

			var available = await cut.IsAvailableAsync(TestContext.Current.CancellationToken);

			available.Should().BeTrue();
			handler.Requests.Should().ContainSingle();
			handler.Requests[0].RequestUri!.ToString().Should().Be("http://test/api/data/health");
		}

		[Fact]
		public async Task IsAvailableAsync_ShouldReturnFalse_WhenHealthReturnsNonSuccess()
		{
			var handler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
			var cut = CreateProbe(handler);

			var available = await cut.IsAvailableAsync(TestContext.Current.CancellationToken);

			available.Should().BeFalse();
		}

		[Fact]
		public async Task IsAvailableAsync_ShouldReturnFalse_WhenClientCreationThrows()
		{
			// A misconfigured named client surfaces as a non-transport exception; the probe must still
			// report "not available" instead of blanking the readiness gate.
			var factory = new Mock<IHttpClientFactory>();
			factory.Setup(f => f.CreateClient(ServerDataClient.ClientName)).Throws(new InvalidOperationException("client not registered"));
			var cut = new ServerDataAvailabilityProbe(factory.Object, new Mock<ILogger<ServerDataAvailabilityProbe>>().Object);

			var available = await cut.IsAvailableAsync(TestContext.Current.CancellationToken);

			available.Should().BeFalse();
		}

		[Fact]
		public async Task IsAvailableAsync_ShouldRethrow_WhenCallerTokenAlreadyCancelled()
		{
			var handler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK));
			var cut = CreateProbe(handler);

			using var cancellationTokenSource = new CancellationTokenSource();
			await cancellationTokenSource.CancelAsync();

			var act = async () => await cut.IsAvailableAsync(cancellationTokenSource.Token);
			await act.Should().ThrowAsync<OperationCanceledException>();
		}
	}
}