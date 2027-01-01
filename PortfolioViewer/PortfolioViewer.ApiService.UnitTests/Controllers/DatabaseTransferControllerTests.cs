using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using AwesomeAssertions;
using GhostfolioSidekick.Configuration;
using GhostfolioSidekick.Database;
using GhostfolioSidekick.PortfolioViewer.ApiService.Auth;
using GhostfolioSidekick.PortfolioViewer.ApiService.Controllers;
using GhostfolioSidekick.PortfolioViewer.ApiService.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.ResponseCompression;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit.v3;

namespace GhostfolioSidekick.PortfolioViewer.ApiService.UnitTests.Controllers
{
	/// <summary>
	/// Pipeline-level tests for the whole-database transfer endpoint (GET /api/data/database), mirroring
	/// the DataApiAuthTests pattern: real TestServer pipeline with the SAME guard extension Program.cs
	/// ships, real controllers, and a real seeded SQLite database file (seeding pattern from
	/// SyncGrpcServiceTests.TestDb) so the endpoint's snapshot runs against actual SQLite semantics.
	/// Contract under test: 200 → application/octet-stream body that is exactly ONE GZIP layer over a
	/// valid SQLite file; 401 without token; 500 when the snapshot fails (no path leakage).
	/// </summary>
	public class DatabaseTransferControllerTests : IAsyncLifetime, IAsyncDisposable
	{
		private const string Token = "test-access-token";

		// SQLite file magic header, including the trailing NUL byte.
		private const string SqliteMagicHeader = "SQLite format 3\0";

		private WebApplication _app = null!;
		private HttpClient _client = null!;

		private string _databasePath = null!;

		// Kept as a field so the snapshot-failure test can re-setup the path to a missing file without
		// rebuilding the pipeline (Moq: a later Setup replaces the earlier behavior; xUnit runs methods
		// of a class sequentially, so re-setup/restore is safe).
		private Mock<IConfigurationHelper> _configurationHelper = null!;

		public async ValueTask InitializeAsync()
		{
			// Seed a real SQLite database file with the DatabaseContext schema so the snapshot contains a
			// known table we can verify after decompression.
			_databasePath = Path.Combine(Path.GetTempPath(), $"apitest_db_{Guid.NewGuid():N}.db");
			var options = new DbContextOptionsBuilder<DatabaseContext>()
				.UseSqlite($"Data Source={_databasePath}")
				.Options;
			using (var context = new DatabaseContext(options))
			{
				await context.Database.EnsureCreatedAsync(TestContext.Current.CancellationToken);
			}

			var builder = WebApplication.CreateBuilder(new WebApplicationOptions { Args = [] });
			builder.Logging.ClearProviders();
			builder.WebHost.UseTestServer();

			var applicationSettings = new Mock<IApplicationSettings>();
			_ = applicationSettings.Setup(x => x.GhostfolioAccessToken).Returns(Token);
			builder.Services.AddSingleton(applicationSettings.Object);

			_configurationHelper = new Mock<IConfigurationHelper>();
			_ = _configurationHelper.Setup(x => x.GetConnectionStringBackup()).Returns(_databasePath);
			builder.Services.AddSingleton(_configurationHelper.Object);

			builder.Services.AddResponseCompression(options =>
			{
				options.EnableForHttps = true;
				options.Providers.Add<BrotliCompressionProvider>();
				options.Providers.Add<GzipCompressionProvider>();
			});
			builder.Services.AddControllers().AddApplicationPart(typeof(DatabaseTransferController).Assembly);

			_app = builder.Build();

			// Ordering mirrors Program.cs: compression branch (excluding the transfer path) BEFORE
			// UseRouting, then the SAME guard extension, then controllers, then an SPA-fallback stand-in
			// that must never be reached by /api/data/* requests.
			_app.UseWhen(
				context => context.Request.Path.StartsWithSegments("/api/data", StringComparison.OrdinalIgnoreCase)
					&& !context.Request.Path.StartsWithSegments("/api/data/database", StringComparison.OrdinalIgnoreCase),
				branch => branch.UseResponseCompression());
			_app.UseRouting();
			_app.UseDataApiAuthGuard();
			_app.MapControllers();
			_app.MapFallback(async context =>
			{
				context.Response.ContentType = "text/html";
				await context.Response.WriteAsync("<!DOCTYPE html><html><body>SPA fallback</body></html>");
			});

			await _app.StartAsync(TestContext.Current.CancellationToken);
			_client = _app.GetTestClient();
		}

		public async ValueTask DisposeAsync()
		{
			_client.Dispose();
			await _app.DisposeAsync();

			try
			{
				File.Delete(_databasePath);
			}
			catch
			{
				// Ignore — best-effort cleanup of the temp seed file.
			}
		}

		[Fact]
		public async Task DatabaseEndpoint_WithToken_Returns200_GzipOctetStream_OverValidSqliteFile()
		{
			var request = new HttpRequestMessage(HttpMethod.Get, "/api/data/database");
			request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Token);

			// Real browsers/fetch always send Accept-Encoding — proves the response compression
			// middleware does not add a second compression layer on top of the endpoint's GZIP body.
			request.Headers.AcceptEncoding.ParseAdd("gzip, deflate, br");

			var response = await _client.SendAsync(request, TestContext.Current.CancellationToken);

			response.StatusCode.Should().Be(HttpStatusCode.OK);
			response.Content.Headers.ContentType?.MediaType.Should().Be("application/octet-stream");
			response.Headers.Contains("Content-Encoding").Should().BeFalse(
				"contract: the client decompresses explicitly with GZipStream; Content-Encoding risks browser auto-decompression double-handling");

			var compressed = await response.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken);
			compressed.Should().NotBeEmpty();

			var databaseBytes = await DecompressAsync(compressed);
			databaseBytes.Length.Should().BeGreaterThan(SqliteMagicHeader.Length);
			Encoding.UTF8.GetString(databaseBytes, 0, SqliteMagicHeader.Length).Should().Be(
				SqliteMagicHeader, "the decompressed body must be a valid SQLite database file");

			// The snapshot must carry the seeded DatabaseContext schema (known table from the real context).
			var snapshotPath = Path.Combine(Path.GetTempPath(), $"apitest_snapshot_{Guid.NewGuid():N}.db");
			await File.WriteAllBytesAsync(snapshotPath, databaseBytes, TestContext.Current.CancellationToken);
			try
			{
				await using var connection = new SqliteConnection($"Data Source={snapshotPath};Pooling=False");
				await connection.OpenAsync(TestContext.Current.CancellationToken);

				await using var command = connection.CreateCommand();
				command.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = 'Platforms'";
				var count = await command.ExecuteScalarAsync(TestContext.Current.CancellationToken);

				Convert.ToInt64(count).Should().Be(1, "the snapshot must contain the seeded DatabaseContext schema");
			}
			finally
			{
				File.Delete(snapshotPath);
			}
		}

		[Fact]
		public async Task DatabaseEndpoint_WithoutToken_Returns401_NeverFallsThroughToFallback()
		{
			var response = await _client.GetAsync("/api/data/database", TestContext.Current.CancellationToken);

			response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
			response.Headers.TryGetValues("WWW-Authenticate", out var authValues).Should().BeTrue(
				"RFC 6750: a 401 from a bearer-protected resource advertises the scheme");
			authValues.Should().Contain("Bearer");

			var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
			body.Should().NotContain("SPA fallback");
			response.Content.Headers.ContentType?.MediaType.Should().NotBe("text/html");
		}

		[Fact]
		public async Task DatabaseEndpoint_SnapshotFails_Returns500_WithoutLeakingPaths()
		{
			var missingPath = Path.Combine(Path.GetTempPath(), $"apitest_missing_{Guid.NewGuid():N}.db");
			_ = _configurationHelper.Setup(x => x.GetConnectionStringBackup()).Returns(missingPath);
			try
			{
				var request = new HttpRequestMessage(HttpMethod.Get, "/api/data/database");
				request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Token);

				var response = await _client.SendAsync(request, TestContext.Current.CancellationToken);

				response.StatusCode.Should().Be(HttpStatusCode.InternalServerError);

				var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
				body.Should().NotContain(Path.GetTempPath(), "error responses must not leak file paths");
			}
			finally
			{
				_ = _configurationHelper.Setup(x => x.GetConnectionStringBackup()).Returns(_databasePath);
			}
		}

		private static async Task<byte[]> DecompressAsync(byte[] compressed)
		{
			await using var compressedStream = new MemoryStream(compressed);
			await using var gzipStream = new GZipStream(compressedStream, CompressionMode.Decompress);

			using var output = new MemoryStream();
			await gzipStream.CopyToAsync(output, TestContext.Current.CancellationToken);
			return output.ToArray();
		}
	}
}