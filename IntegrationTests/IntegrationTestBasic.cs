using AwesomeAssertions;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Configurations;
using DotNet.Testcontainers.Containers;
using DotNet.Testcontainers.Images;
using DotNet.Testcontainers.Networks;
using System.Diagnostics;
using GhostfolioSidekick.Configuration;
using GhostfolioSidekick.GhostfolioAPI.API;
using GhostfolioSidekick.Tools.TestUtilities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using Testcontainers.PostgreSql;
using Testcontainers.Redis;

namespace GhostfolioSidekick.IntegrationTests
{
	[Collection("IntegrationTest")]
	public partial class IntegrationTestBasic : IAsyncLifetime
	{
		private const bool ReuseContainers = false;
		private const string TestContainerHostName = "host.testcontainers.internal";

		private const string Username = "testuser";
		private const string Password = "testpassword";
		private const string Database = "testdb";

		private const string NonAdminUsername = "nonadmin";
		private const string NonAdminPassword = "nonadminpassword";
		private const string NonAdminEmail = "nonadmin@test.com";

		private const int ReditPort = 6379;
		private const int PostgresPort = 5432;
		private const int GhostfolioPort = 3333;

		// Digit-boundary match for a 401 status: a bare Contains("401") false-positives on decimal
		// amounts (e.g. "0.246401999..." contains "401"), which made the unauthorized-log filter flaky
		// whenever the live exchange rate happened to produce those digits. The comma guard covers
		// thousands-grouped amounts ("1,401.99"). Generated at compile time (SYSLIB1045).
		[GeneratedRegex(@"(?<![\d,])401(?!\d)")]
		private static partial Regex Unauthorized401Regex();

		private PostgreSqlContainer postgresContainer = default!;
		private INetwork network = default!;
		private RedisContainer redisContainer = default!;
		private IContainer ghostfolioContainer = default!;
		private static HttpClient httpClient = default!;
		private AuthData? authToken;

		private readonly Dictionary<string, int> AccountsWithExpectedNumbers = new()
		{
			{ "TestAccount1", 2 },
			{ "TestAccount2", 1 },
		};

		[Fact(Timeout = 600000)]
		public async Task CanSetupGhostfolioDependencies()
		{
			string url = new UriBuilder(Uri.UriSchemeHttp, ghostfolioContainer.Hostname, ghostfolioContainer.GetMappedPublicPort(GhostfolioPort)).Uri.ToString();
			_ = authToken.Should().NotBeNull();

			var testLogger = new TestLogger("Service SyncActivitiesWithGhostfolioTask has executed.");
			var (testHost, apiWrapper) = await InitializeSidekickForTestAsync(url, authToken!.AccessToken, "./Files/ghostfolio.db", testLogger, allowAdminCalls: true);

			await WaitForSyncAsync(testLogger, TimeSpan.FromMinutes(10), TestContext.Current.CancellationToken);

			await VerifyInstance(apiWrapper);
		}

		/// <summary>
		/// Integration test: Non-admin user sync with AllowAdminCalls=false.
		/// Spins up own containers, creates non-admin user, verifies sync.
		/// </summary>
		[Fact(Timeout = 600000)]
		public async Task GhostfolioNonAdminUserSyncTest()
		{
			// Reference the token so an exceeded Timeout terminates promptly (xUnit1069); the runnable observes cancellation via TestContext.Current.CancellationToken.
			TestContext.Current.CancellationToken.ThrowIfCancellationRequested();

			Assert.True(await TestRetry.RunAsync(GhostfolioNonAdminUserSyncTest_Runnable), "Test failed after all retry attempts.");
		}

		private async Task GhostfolioNonAdminUserSyncTest_Runnable()
		{
			await using var infra = await CreateContainerInfrastructureAsync();

			var url = infra.GhostfolioUrl;

			// Create admin user (first user).
			var adminAuth = await CreateAdminUserAsync(url);

			// Create non-admin user authenticated as admin.
			var nonAdminAuth = await CreateNonAdminUserAsync(url, adminAuth);

			// Initialize sidekick with non-admin token.
			var dbPath = Path.Combine(Path.GetTempPath(), $"ghostfolio_sidekick_non_admin_{Guid.NewGuid():N}.db");
			if (System.IO.File.Exists(dbPath))
			{
				System.IO.File.Delete(dbPath);
			}

			var testLogger = new TestLogger("Service SyncAccountsWithGhostfolioTask has executed.");
			var (testHost, apiWrapper) = await InitializeSidekickForTestAsync(url, nonAdminAuth.AccessToken, dbPath, testLogger, allowAdminCalls: false);

			// Wait for sync to complete.
			await WaitForSyncAsync(testLogger, TimeSpan.FromMinutes(5), TestContext.Current.CancellationToken);

			_ = testLogger.IsTriggered.Should().BeTrue(because: "non-admin sync must complete without admin endpoint errors");

			// Verify no unauthorized/401 errors in logs (digit-boundary regex — see Unauthorized401Regex).
			var unauthorizedMessages = testLogger.Messages.Where(m => Unauthorized401Regex().IsMatch(m) || m.Contains("Unauthorized", StringComparison.OrdinalIgnoreCase)).ToList();
			unauthorizedMessages.Should().BeEmpty(because: "non-admin sync should not produce any unauthorized errors");

			// Verify accounts exist (AccountExistsAsync uses api/v1/account which works for non-admin).
			_ = (await apiWrapper.AccountExistsAsync("TestAccount1")).Should().BeTrue(because: "non-admin sync should create accounts in Ghostfolio");
			_ = (await apiWrapper.AccountExistsAsync("TestAccount2")).Should().BeTrue(because: "non-admin sync should create accounts in Ghostfolio");
		}

		/// <summary>
		/// Integration test: Non-admin user sync verifies no platform creation attempts.
		/// </summary>
		[Fact(Timeout = 600000)]
		public async Task GhostfolioNonAdminUserSyncWithPlatformTest()
		{
			await using var infra = await CreateContainerInfrastructureAsync();
			var url = infra.GhostfolioUrl;

			// Wait for Ghostfolio to be fully ready.
			for (int i = 0; i < 30; i++)
			{
				try
				{
					var pingResp = await httpClient.GetAsync(url, TestContext.Current.CancellationToken);
					if (pingResp.IsSuccessStatusCode) break;
				}
				catch {
					// Ignore exceptions and retry
				}
				await Task.Delay(2000, TestContext.Current.CancellationToken);
			}

			// Create admin user (first user).
			var adminAuth = await CreateAdminUserAsync(url);

			// Create non-admin user authenticated as admin.
			var nonAdminAuth = await CreateNonAdminUserAsync(url, adminAuth);

			// Initialize sidekick with non-admin token.
			var dbPath = Path.Combine(Path.GetTempPath(), $"ghostfolio_sidekick_non_admin_{Guid.NewGuid():N}.db");
			if (System.IO.File.Exists(dbPath))
			{
				System.IO.File.Delete(dbPath);
			}

			var testLogger = new TestLogger("Service SyncAccountsWithGhostfolioTask has executed.");
			var (testHost, apiWrapper) = await InitializeSidekickForTestAsync(url, nonAdminAuth.AccessToken, dbPath, testLogger, allowAdminCalls: false);

			// Wait for sync to complete.
			await WaitForSyncAsync(testLogger, TimeSpan.FromMinutes(5), TestContext.Current.CancellationToken);

			_ = testLogger.IsTriggered.Should().BeTrue(because: "non-admin sync must complete");

			// Verify no platform creation attempts in logs
			var platformAttempts = testLogger.Messages.Where(m => m.Contains("CreatePlatform", StringComparison.OrdinalIgnoreCase)).ToList();
			platformAttempts.Should().BeEmpty(because: "non-admin sync should not attempt platform creation");
		}

		/// <summary>
	/// Container infrastructure for a single test (auto-disposed).
	/// </summary>
	sealed class ContainerInfrastructure : IAsyncDisposable
	{
		public INetwork Network { get; }
		public PostgreSqlContainer Postgres { get; }
		public RedisContainer Redis { get; }
		public IContainer Ghostfolio { get; }
		public string GhostfolioUrl { get; }

		public ContainerInfrastructure(INetwork network, PostgreSqlContainer postgres, RedisContainer redis, IContainer ghostfolio, string url)
		{
			Network = network;
			Postgres = postgres;
			Redis = redis;
			Ghostfolio = ghostfolio;
			GhostfolioUrl = url;
		}

		public async ValueTask DisposeAsync()
		{
			await Ghostfolio.StopAsync();
			await Ghostfolio.DisposeAsync();
			await Postgres.StopAsync();
			await Postgres.DisposeAsync();
			await Redis.StopAsync();
			await Redis.DisposeAsync();
			await Network.DisposeAsync();
		}
	}

	/// <summary>
	/// Create isolated container infrastructure for a single test. Auto-disposed via await using.
	/// </summary>
	private static async Task<ContainerInfrastructure> CreateContainerInfrastructureAsync()
	{
		var network = new NetworkBuilder()
			.WithCleanUp(true)
			.WithName($"ghostfolio-{Guid.NewGuid():N}")
			.Build();

		var postgres = new PostgreSqlBuilder("postgres:16")
			.WithUsername(Username)
			.WithPassword(Password)
			.WithDatabase(Database)
			.WithNetwork(network)
			.WithNetworkAliases("postgrescontainer")
			.WithImagePullPolicy(PullPolicy.Always)
			.Build();

		var redis = new RedisBuilder("redis")
			.WithNetwork(network)
			.WithImagePullPolicy(PullPolicy.Always)
			.Build();

		await postgres.StartAsync(TestContext.Current.CancellationToken);
		await redis.StartAsync(TestContext.Current.CancellationToken);

		await TestcontainersSettings.ExposeHostPortsAsync(postgres.GetMappedPublicPort(PostgresPort), TestContext.Current.CancellationToken);
		await TestcontainersSettings.ExposeHostPortsAsync(redis.GetMappedPublicPort(ReditPort), TestContext.Current.CancellationToken);

		var ghostfolio = BuildGhostfolioContainer(network, redis);
		await ghostfolio.StartAsync(TestContext.Current.CancellationToken);
		await TestcontainersSettings.ExposeHostPortsAsync(ghostfolio.GetMappedPublicPort(GhostfolioPort), TestContext.Current.CancellationToken);

		var url = new UriBuilder(Uri.UriSchemeHttp, ghostfolio.Hostname, ghostfolio.GetMappedPublicPort(GhostfolioPort)).Uri.ToString();

		return new ContainerInfrastructure(network, postgres, redis, ghostfolio, url);
	}

	/// <summary>
	/// Build (but don't start) a Ghostfolio container.
	/// </summary>
	private static IContainer BuildGhostfolioContainer(INetwork network, RedisContainer redis)
	{
		return new ContainerBuilder("ghostfolio/ghostfolio:latest")
			.WithPortBinding(GhostfolioPort, true)
			.WithEnvironment("ACCESS_TOKEN_SALT", Guid.NewGuid().ToString())
			.WithEnvironment("JWT_SECRET_KEY", Guid.NewGuid().ToString())
			.WithEnvironment("IS_AUTH_ENABLED", "true")
			.WithEnvironment("REDIS_HOST", TestContainerHostName)
			.WithEnvironment("REDIS_PASSWORD", string.Empty)
			.WithEnvironment("REDIS_PORT", redis.GetMappedPublicPort(ReditPort).ToString())
			.WithEnvironment("DATABASE_URL", $"postgresql://{Username}:{Password}@postgrescontainer/{Database}")
			.WithEnvironment("POSTGRES_DB", Database)
			.WithEnvironment("POSTGRES_PASSWORD", Password)
			.WithEnvironment("POSTGRES_USER", Username)
			.WithEnvironment("REQUEST_TIMEOUT", "60000")
			.WithWaitStrategy(Wait.ForUnixContainer().UntilInternalTcpPortIsAvailable(GhostfolioPort))
			.WithNetwork(network)
			.WithImagePullPolicy(PullPolicy.Always)
			.Build();
	}

	/// <summary>
	/// Create admin user (first user registration).
	/// </summary>
	private static async Task<AuthData> CreateAdminUserAsync(string url)
	{
		var request = new HttpRequestMessage(HttpMethod.Post, $"{url}api/v1/user")
		{
			Content = new StringContent("{}")
		};
		var response = await httpClient.SendAsync(request, TestContext.Current.CancellationToken);
		_ = response.EnsureSuccessStatusCode();
		var auth = await response.Content.ReadFromJsonAsync<AuthData>(cancellationToken: TestContext.Current.CancellationToken);
		_ = auth.Should().NotBeNull();
		return auth!;
	}

	/// <summary>
	/// Create non-admin user (authenticated as admin).
	/// </summary>
	private static async Task<AuthData> CreateNonAdminUserAsync(string url, AuthData adminAuth)
	{
		var body = System.Text.Json.JsonSerializer.Serialize(new
		{
			username = NonAdminUsername,
			otp2faSecret = (string?)null,
			oneTimePassword = (string?)null,
			password = NonAdminPassword,
			email = NonAdminEmail
		});
		var request = new HttpRequestMessage(HttpMethod.Post, $"{url}api/v1/user")
		{
			Content = new StringContent(body)
		};
		request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", adminAuth.AccessToken);
		var response = await httpClient.SendAsync(request, TestContext.Current.CancellationToken);
		_ = response.EnsureSuccessStatusCode();
		var auth = await response.Content.ReadFromJsonAsync<AuthData>(cancellationToken: TestContext.Current.CancellationToken);
		_ = auth.Should().NotBeNull();
		auth!.AccessToken.Should().NotBeNullOrEmpty();
		return auth;
	}

	/// <summary>
	/// Initialize sidekick host for a test. Returns (host, apiWrapper) tuple.
	/// </summary>
	private static async Task<(IHostedService Host, IApiWrapper ApiWrapper)> InitializeSidekickForTestAsync(string url, string accessToken, string dbPath, TestLogger testLogger, bool allowAdminCalls)
	{
		// Clean up existing database file if present
		if (System.IO.File.Exists(dbPath))
		{
			System.IO.File.Delete(dbPath);
		}

		Environment.SetEnvironmentVariable("GHOSTFOLIO_URL", url);
		Environment.SetEnvironmentVariable("GHOSTFOLIO_ACCESTOKEN", accessToken);
		Environment.SetEnvironmentVariable("FILEIMPORTER_PATH", "./Files/");
		Environment.SetEnvironmentVariable("CONFIGURATIONFILE_PATH", "./Files/config.json");
		Environment.SetEnvironmentVariable("DATABASE_PATH", dbPath);
		Environment.SetEnvironmentVariable("TROTTLE_WAITINSECONDS", "0");

		var testHost = Program
			.CreateHostBuilder()
			.ConfigureServices((hostContext, services) =>
			{
				_ = services.AddSingleton<ILogger<TimedHostedService>>(testLogger);
			})
			.Build();

		if (!allowAdminCalls)
		{
			var settings = testHost.Services.GetRequiredService<IApplicationSettings>();
			((ApplicationSettings)settings).AllowAdminCalls = false;
		}

		var host = testHost.Services.GetService<IHostedService>();
		var apiWrapper = testHost.Services.GetRequiredService<IApiWrapper>();

		await host!.StartAsync(CancellationToken.None);

		return (host, apiWrapper);
	}

	/// <summary>
	/// Wait for sync to complete, with timeout and log dump on failure.
	/// </summary>
	private static async Task WaitForSyncAsync(TestLogger testLogger, TimeSpan timeout, CancellationToken cancellationToken)
	{
		var stopwatch = System.Diagnostics.Stopwatch.StartNew();
		while (!testLogger.IsTriggered && stopwatch.Elapsed < timeout)
		{
			await Task.Delay(1000, cancellationToken);
		}

		if (!testLogger.IsTriggered)
		{
			var lastMessages = testLogger.Messages.TakeLast(50).ToArray();
			throw new Exception($"Sync did not complete within {timeout}. Last {lastMessages.Length} log messages: {string.Join("\n", lastMessages)}");
		}
	}

	private const string NetworkName = "ghostfolio-network";

	public async ValueTask InitializeAsync()
		{
		// Clean up any leftover network from a previous crashed/aborted run.
		await DeleteNetworkIfExistsAsync(NetworkName).ConfigureAwait(false);

		network = new NetworkBuilder()
			.WithCleanUp(true)
			.WithName(NetworkName)
			.Build();

			await InitializePostgresContainer(network).ConfigureAwait(false);
			await InitializeRedisContainer(network).ConfigureAwait(false);
			await InitializeGhostfolioContainer(network).ConfigureAwait(false);

			// Initialize HttpClient.
			httpClient = new HttpClient();

			// Ensure the containers are running.
			EnsureContainersAreRunning();

			// Can access the Ghostfolio container.
			var ghostfolioUri = new UriBuilder(Uri.UriSchemeHttp, ghostfolioContainer.Hostname, ghostfolioContainer.GetMappedPublicPort(GhostfolioPort)).Uri;
			var response = await httpClient.GetAsync(ghostfolioUri, TestContext.Current.CancellationToken).ConfigureAwait(false);
			_ = response.EnsureSuccessStatusCode();

			// Create admin user (first user is admin).
			response = await httpClient.PostAsync($"{ghostfolioUri}api/v1/user", new StringContent("{}")).ConfigureAwait(false);
			_ = response.EnsureSuccessStatusCode();
			authToken = await response.Content.ReadFromJsonAsync<AuthData>().ConfigureAwait(false);
		}

		public async ValueTask DisposeAsync()
		{
			// Dispose HttpClient.
			httpClient.Dispose();

			// Stop and dispose the Ghostfolio container.
			await ghostfolioContainer.StopAsync().ConfigureAwait(false);
			await ghostfolioContainer.DisposeAsync().ConfigureAwait(false);

			// Stop and dispose the PostgreSQL container.
			await postgresContainer.StopAsync().ConfigureAwait(false);
			await postgresContainer.DisposeAsync().ConfigureAwait(false);

			// Stop and dispose the Redis container.
			await redisContainer.StopAsync().ConfigureAwait(false);
			await redisContainer.DisposeAsync().ConfigureAwait(false);

			// Dispose the network.
			await DeleteNetworkIfExistsAsync(network).ConfigureAwait(false);
		}


		private async Task VerifyInstance(IApiWrapper apiWrapper)
		{
			foreach (var item in AccountsWithExpectedNumbers)
			{
				var account = await apiWrapper.GetAccountByName(item.Key);
				_ = account.Should().NotBeNull();

				var activities = await apiWrapper.GetActivitiesByAccount(account!);
				_ = activities.Should().HaveCount(item.Value);
			}

			await VerifyFeesAreProcessed(apiWrapper);
		}

		private static async Task VerifyFeesAreProcessed(IApiWrapper apiWrapper)
		{
			var account = await apiWrapper.GetAccountByName("TestAccount1");
			_ = account.Should().NotBeNull();

			var activities = await apiWrapper.GetActivitiesByAccount(account!);
			var buyActivities = activities.OfType<Model.Activities.Types.BuyActivity>().ToList();

			_ = buyActivities.Should().NotBeEmpty("TestAccount1 should have Buy activities with fees");
			_ = buyActivities.Should().AllSatisfy(a =>
			{
				_ = a.Fees.Should().HaveCount(1, $"buy activity {a.TransactionId} should have exactly one fee");
				_ = a.Fees.First().Amount.Should().Be(0.02m, $"buy activity {a.TransactionId} should have a fee of 0.02");
			});
		}

		private async Task InitializePostgresContainer(INetwork network)
		{
			postgresContainer = new PostgreSqlBuilder("postgres:16")
				.WithReuse(ReuseContainers)
				.WithUsername(Username)
				.WithPassword(Password)
				.WithDatabase(Database)
				.WithPortBinding(PostgresPort, true)
				.WithWaitStrategy(Wait.ForUnixContainer().UntilInternalTcpPortIsAvailable(PostgresPort))
				.WithNetwork(network)
				.WithNetworkAliases("postgrescontainer")
				.WithImagePullPolicy(PullPolicy.Always)
				.Build();
			await postgresContainer.StartAsync().ConfigureAwait(false);

			// Given
			const string scriptContent = "SELECT 1;";

			// When
			var execResult = await postgresContainer.ExecScriptAsync(scriptContent).ConfigureAwait(false);

			// Then
			_ = execResult.ExitCode.Should().Be(0L, execResult.Stderr);
			_ = execResult.Stderr.Should().BeEmpty();
		}

		private async Task InitializeRedisContainer(INetwork network)
		{
			redisContainer = new RedisBuilder("redis")
				.WithReuse(ReuseContainers)
				.WithPortBinding(ReditPort, true)
				.WithWaitStrategy(Wait.ForUnixContainer().UntilInternalTcpPortIsAvailable(ReditPort))
				.WithNetwork(network)
				.WithImagePullPolicy(PullPolicy.Always)
				.Build();
			await redisContainer.StartAsync().ConfigureAwait(false);
		}

		private async Task InitializeGhostfolioContainer(INetwork network)
		{
			await TestcontainersSettings.ExposeHostPortsAsync(postgresContainer.GetMappedPublicPort(PostgresPort)).ConfigureAwait(false);
			await TestcontainersSettings.ExposeHostPortsAsync(redisContainer.GetMappedPublicPort(ReditPort)).ConfigureAwait(false);

			ghostfolioContainer = BuildGhostfolioContainer(network, redisContainer);

			try
			{
				await ghostfolioContainer.StartAsync().ConfigureAwait(false);
			}
			catch (Exception)
			{
				var (Stdout, Stderr) = await ghostfolioContainer.GetLogsAsync().ConfigureAwait(false);
				throw new Exception(Stderr + Stdout);
			}

			await TestcontainersSettings.ExposeHostPortsAsync(ghostfolioContainer.GetMappedPublicPort(GhostfolioPort)).ConfigureAwait(false);
		}

		private static async Task DeleteNetworkIfExistsAsync(INetwork? network)
		{
			if (network != null)
			{
				await network.DisposeAsync();
			}
		}

		private static async Task DeleteNetworkIfExistsAsync(string networkName)
		{
			try
			{
				var process = Process.Start(new ProcessStartInfo
				{
					FileName = "docker",
					Arguments = $"network inspect {networkName} -f '{{{{.Id}}}}'",
					RedirectStandardOutput = true,
					RedirectStandardError = true,
					UseShellExecute = false,
					CreateNoWindow = true
				});
				await process!.WaitForExitAsync();

				if (process.ExitCode == 0)
				{
					var process2 = Process.Start(new ProcessStartInfo
					{
						FileName = "docker",
						Arguments = $"network rm {networkName}",
						RedirectStandardOutput = true,
						RedirectStandardError = true,
						UseShellExecute = false,
						CreateNoWindow = true
					});
					await process2!.WaitForExitAsync();
				}
			}
			catch
			{
				// Network doesn't exist or Docker is unavailable — safe to ignore.
			}
		}

		private void EnsureContainersAreRunning()
		{
			_ = postgresContainer.State.Should().Be(TestcontainersStates.Running, "the PostgreSQL container should be running.");
			_ = redisContainer.State.Should().Be(TestcontainersStates.Running, "the Redis container should be running.");
			_ = ghostfolioContainer.State.Should().Be(TestcontainersStates.Running, "the Ghostfolio container should be running.");
		}

	}
}


