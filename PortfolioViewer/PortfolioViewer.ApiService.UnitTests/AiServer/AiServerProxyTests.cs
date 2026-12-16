using System.Net;
using AwesomeAssertions;
using GhostfolioSidekick.PortfolioViewer.ApiService.AiServer;
using Xunit.v3;

namespace GhostfolioSidekick.PortfolioViewer.ApiService.UnitTests.AiServer
{
	/// <summary>
	/// Unit tests for the model-state probe internals of <see cref="AiServerProxy"/>.
	/// </summary>
	public class AiServerProxyTests
	{
		[Fact]
		public async Task TryGetLoadedModelAsync_CallerAlreadyCancelled_PropagatesOperationCanceled()
		{
			using var cts = new CancellationTokenSource();
			await cts.CancelAsync();

			var handler = new CancellationAwareHandler();
			using var client = new HttpClient(handler) { BaseAddress = new Uri("http://inference.test/") };

			var act = async () => await AiServerProxy.TryGetLoadedModelAsync(client, cts.Token);

			// Caller cancellation must propagate as OperationCanceledException (not be converted into HttpRequestException),
			// so endpoints can tell "the client went away" apart from "the server is unreachable".
			await act.Should().ThrowAsync<OperationCanceledException>();
		}

		private sealed class CancellationAwareHandler : HttpMessageHandler
		{
			protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
			{
				cancellationToken.ThrowIfCancellationRequested();
				return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"data":[]}""") });
			}
		}
	}
}