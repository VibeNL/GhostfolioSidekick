using AwesomeAssertions;
using GhostfolioSidekick.PortfolioViewer.ApiService.AiServer;
using Microsoft.AspNetCore.Http;
using Xunit.v3;

namespace GhostfolioSidekick.PortfolioViewer.ApiService.UnitTests.AiServer
{
	/// <summary>
	/// Tests for the bearer-token authorization protecting the inference server endpoints (/v1/*).
	/// </summary>
	public class AiServerAuthTests
	{
		private const string Token = "test-access-token";

		private static HttpRequest CreateRequest(string path, string? authorization = null)
		{
			var context = new DefaultHttpContext();
			context.Request.Path = path;
			if (authorization is not null)
				context.Request.Headers.Authorization = authorization;

			return context.Request;
		}

		[Theory]
		[InlineData("/v1/models/state")]
		[InlineData("/v1/chat/completions")]
		[InlineData("/V1/Models/State")] // route matching is case-insensitive
		public void Protects_InferenceServerPaths_ReturnsTrue(string path) => AiServerAuth.Protects(CreateRequest(path)).Should().BeTrue();

		[Theory]
		[InlineData("/api/valuations")]
		[InlineData("/")]
		[InlineData("/v1x/models")] // segment boundary, not the /v1 prefix
		[InlineData("/V1x/models")] // case-insensitive but still a different first segment
		public void Protects_OtherPaths_ReturnsFalse(string path) => AiServerAuth.Protects(CreateRequest(path)).Should().BeFalse();

		[Fact]
		public void IsAuthorized_NoTokenConfigured_ReturnsFalse()
			=> AiServerAuth.IsAuthorized(CreateRequest("/v1/models/state", "Bearer anything"), "").Should().BeFalse();

		[Theory]
		[InlineData(null)] // no Authorization header at all
		[InlineData("")] // empty header
		public void IsAuthorized_MissingHeader_ReturnsFalse(string? authorization)
			=> AiServerAuth.IsAuthorized(CreateRequest("/v1/models/state", authorization), Token).Should().BeFalse();

		[Theory]
		[InlineData("Bearer wrong-token")]
		[InlineData("BearerX test-access-token")] // malformed scheme
		public void IsAuthorized_WrongToken_ReturnsFalse(string authorization)
			=> AiServerAuth.IsAuthorized(CreateRequest("/v1/models/state", authorization), Token).Should().BeFalse();

		[Fact]
		public void IsAuthorized_CorrectToken_ReturnsTrue()
			=> AiServerAuth.IsAuthorized(CreateRequest("/v1/models/state", $"Bearer {Token}"), Token).Should().BeTrue();
	}
}
