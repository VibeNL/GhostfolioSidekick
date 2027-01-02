using GhostfolioSidekick.Configuration;
using GhostfolioSidekick.Database;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Moq;
using System.Data.Common;
using System.Diagnostics;
using System.Reflection;

namespace PortfolioViewer.WASM.UITests
{
	// https://danieldonbavand.com/2022/06/13/using-playwright-with-the-webapplicationfactory-to-test-a-blazor-application/
	public class CustomWebApplicationFactory : WebApplicationFactory<GhostfolioSidekick.PortfolioViewer.ApiService.Program>
	{
		private static readonly object PublishGate = new();
		private static bool _wasmEnsured;

		public const string TestAccessToken = "test-token-12345";
		private IHost? _host;
		private Microsoft.Data.Sqlite.SqliteConnection _connection;
		private readonly string _dbPath;

		/// <summary>
		/// Mirrors the production Features:DatabaseTransfer:Enabled flag. Default true — the transfer
		/// endpoint serves the seeded database, so the default UI-test sync exercises the whole-database
		/// transfer path. Set to false BEFORE the first host access to make the endpoint decline with
		/// 503 and force the gRPC row-sync fallback (used by the partial-sync sweep tests).
		/// This must be a property, not a constructor parameter: the factory is also an xUnit
		/// collection fixture, and xUnit cannot resolve constructor arguments for fixtures.
		/// </summary>
		public bool DatabaseTransferEnabled { get; set; } = true;

		public CustomWebApplicationFactory()
		{
			// Ensure WASM publish/copy target is executed (once per run). Serialize rather than skip:
			// later factories must WAIT for the first publish to finish — their Kestrel serves the same
			// ApiService wwwroot, and starting while it is being deleted/recreated would serve missing
			// _framework assets (404s) in the parallel collections.
			// The gate is marked ATTEMPTED before running (not after): if the publish fails or times
			// out, later collections must not each retry the full multi-minute build/publish — the
			// first factory's exception surfaces the problem loudly, the others proceed with whatever
			// wwwroot exists.
			lock (PublishGate)
			{
				if (!_wasmEnsured)
				{
					_wasmEnsured = true;
					EnsureWasmPublishedToApiStaticFiles();
				}
			}

			// Use a file-based SQLite database so EF Core migrations can be applied properly.
			// In-memory SQLite with EnsureCreated() does not create __EFMigrationsHistory,
			// causing GetPendingMigrationsAsync() to fail with "no such table".
			_dbPath = Path.Combine(Path.GetTempPath(), $"GhostfolioSidekickUITest_{Guid.NewGuid():n}.db");

			// Create and open the file-based SQLite connection
			_connection = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={_dbPath}");
			_connection.Open();
		}

		// Cache the Kestrel server address for THIS factory instance (each parallel collection gets its
		// own factory + its own dynamic-port Kestrel, so the address must not be shared across instances —
		// a static cache would point later collections at a disposed server).
		private string? _cachedServerAddress;
		private readonly object _addressLock = new();

		public string ServerAddress
		{
			get
			{
				// Use cached server address if available
				if (!string.IsNullOrEmpty(_cachedServerAddress))
				{
					return _cachedServerAddress;
				}

				// Force the host to start by accessing CreateDefaultClient
				// This triggers CreateHost which sets up Kestrel and ClientOptions.BaseAddress
				using var _ = CreateDefaultClient();
				lock (_addressLock)
				{
					_cachedServerAddress ??= ClientOptions.BaseAddress.ToString();
				}
				return _cachedServerAddress;
			}
		}

		protected override IHost CreateHost(IHostBuilder builder)
		{
			// Create the host for TestServer now before we
			// modify the builder to use Kestrel instead.
			IHost testHost = builder.Build();

			// Modify the host builder to use Kestrel instead
			// of TestServer so we can listen on a real address.
			_ = builder.ConfigureWebHost(webHostBuilder => webHostBuilder
														.UseKestrel()
														.UseUrls("http://127.0.0.1:0") // Use dynamic port (0 = auto-select available port)
														.UseSetting("ASPNETCORE_ENVIRONMENT", "Production")
														// Mirror the production whole-database-transfer feature flag: true keeps the
														// endpoint serving the seeded DB (default sync = transfer path), false makes it
														// decline with 503 so the client falls back to gRPC row-sync.
														.UseSetting("Features:DatabaseTransfer:Enabled", DatabaseTransferEnabled ? "true" : "false")
															.ConfigureServices(services =>
															{
																// Replace IApplicationSettings with a mock that provides the test token
																Mock<IApplicationSettings> mockSettings = new();
																_ = mockSettings.Setup(x => x.GhostfolioAccessToken).Returns(TestAccessToken);

																// Point the backup database path at the seeded test database so the
																// whole-database transfer endpoint (GET /api/data/database) actually works —
																// matching production, where the backup path is the live server database.
																// Without this the mock returns null, the endpoint 500s, and every sync
																// silently takes the row-based fallback without exercising the transfer path.
																_ = mockSettings.Setup(x => x.BackupDatabaseFilePath).Returns(_dbPath);

																// Remove existing registration and add our mock
																ServiceDescriptor? descriptor = services.SingleOrDefault(d => d.ServiceType == typeof(IApplicationSettings));
																if (descriptor != null)
																{
																	_ = services.Remove(descriptor);
																}
																_ = services.AddSingleton(mockSettings.Object);

																// Remove existing DbContext registrations and replace with file-based SQLite
																var dbContextDescriptors = services.Where(d =>
																		d.ServiceType == typeof(DbContextOptions<DatabaseContext>) ||
																		d.ServiceType == typeof(DatabaseContext) ||
																		d.ServiceType == typeof(IDbContextFactory<DatabaseContext>))
																		.ToList();

																// Remove by index to avoid modifying collection during enumeration
																for (int i = dbContextDescriptors.Count - 1; i >= 0; i--)
																{
																	services.Remove(dbContextDescriptors[i]);
																}

																// Register file-based SQLite database for testing
																// Important: Share the same connection across all DbContext instances
																// to ensure the database persists.
																// Lazy-loading proxies must be enabled to mirror the ApiService
																// production registration (shared WASM.Data services rely on them).
																var connectionString = $"Data Source={_dbPath}";
																_ = services.AddDbContext<DatabaseContext>(options =>
																{
																	_ = options.UseSqlite(connectionString);
																	options.UseLazyLoadingProxies();
																}, ServiceLifetime.Scoped);

																// Also register DbContextFactory with the same connection
																_ = services.AddDbContextFactory<DatabaseContext>(options =>
																{
																	_ = options.UseSqlite(connectionString);
																	options.UseLazyLoadingProxies();
																}, ServiceLifetime.Scoped);
															}));


			// Create and start the Kestrel server before the test server,
			// otherwise due to the way the deferred host builder works
			// for minimal hosting, the server will not get "initialized
			// enough" for the address it is listening on to be available.
			// See https://github.com/dotnet/aspnetcore/issues/33846.
			_host = builder.Build();
			_host.Start();

			// Seed test data
			SeedTestData(_host.Services, ref _connection);

			// Extract the selected dynamic port out of the Kestrel server
			// and assign it onto the client options for convenience so it
			// "just works" as otherwise it'll be the default http://localhost
			// URL, which won't route to the Kestrel-hosted HTTP server.
			IServer server = _host.Services.GetRequiredService<IServer>();
			IServerAddressesFeature? addresses = server.Features.Get<IServerAddressesFeature>();

			ClientOptions.BaseAddress = addresses!.Addresses
				.Select(x => new Uri(x))
				.Last();

			// Return the host that uses TestServer, rather than the real one.
			// Otherwise the internals will complain about the host's server
			// not being an instance of the concrete type TestServer.
			// See https://github.com/dotnet/aspnetcore/pull/34702.
			testHost.Start();
			return testHost;
		}

		protected override void Dispose(bool disposing)
		{
			_host?.Dispose();
			_connection?.Dispose();
			// Clean up the temp database file
			if (File.Exists(_dbPath))
			{
				try
				{
					File.Delete(_dbPath);
				}
				catch
				{
					// Ignore cleanup failures in disposal
				}
			}
			base.Dispose(disposing);
		}

		private static void EnsureWasmPublishedToApiStaticFiles()
		{
			// Build WASM first to ensure source is up-to-date (TypeScript compilation, etc.)
			var assemblyPath = Assembly.GetExecutingAssembly().Location;
			var testDir = Path.GetDirectoryName(assemblyPath) ?? Directory.GetCurrentDirectory();
			var solutionDir = Path.GetFullPath(Path.Combine(testDir, "..", "..", "..", "..", ".."));
			var wasmProj = Path.Combine(solutionDir, "PortfolioViewer", "PortfolioViewer.WASM", "PortfolioViewer.WASM.csproj");

			var buildPsi = new ProcessStartInfo("dotnet", $"build \"{wasmProj}\" -c Debug --no-restore")
			{
				WorkingDirectory = solutionDir,
				RedirectStandardOutput = true,
				RedirectStandardError = true,
				UseShellExecute = false
			};
			try
			{
				using var buildProc = Process.Start(buildPsi)!;
				var stdOutTask = buildProc.StandardOutput.ReadToEndAsync();
				var stdErrTask = buildProc.StandardError.ReadToEndAsync();
				// Bounded wait: an unbounded WaitForExit() here previously risked hanging the entire
				// test host (and process) indefinitely if the child `dotnet build` process stalled
				// (e.g. MSBuild server/NuGet lock contention) — a suspected cause of hangdump artifacts
				// found in TestResults. Fail fast with diagnostics instead.
				if (!buildProc.WaitForExit(TimeSpan.FromMinutes(5)))
				{
					try { buildProc.Kill(entireProcessTree: true); } catch { /* best effort */ }
					Console.WriteLine("[EnsureWasmPublishedToApiStaticFiles] WASM pre-build process timed out after 5 minutes and was killed.");
					Console.WriteLine("[EnsureWasmPublishedToApiStaticFiles] stdout: " + stdOutTask.Result);
					Console.WriteLine("[EnsureWasmPublishedToApiStaticFiles] stderr: " + stdErrTask.Result);
				}
				else
				{
					Console.WriteLine(stdOutTask.Result);
					Console.WriteLine(stdErrTask.Result);
				}
			}
			catch (Exception ex)
			{
				// Build failure is non-fatal — proceed with whatever is in wwwroot, but say why: a
				// compile error here otherwise surfaces later only as mysterious UI-test 404s.
				Console.WriteLine($"[EnsureWasmPublishedToApiStaticFiles] WASM pre-build failed ({ex.Message}); proceeding with existing wwwroot.");
			}

			var apiDebugWwwroot = Path.Combine(solutionDir, "PortfolioViewer", "PortfolioViewer.ApiService", "wwwroot");
			var expectedIndex = Path.Combine(apiDebugWwwroot, "index.html");

			// Skip if wwwroot is newer than every WASM source file (robust to rebuilds).
			// Comparing only against the .csproj file's timestamp is not sufficient: editing
			// a .razor/.cs/.ts/.js file does not touch the .csproj, so that check can incorrectly
			// treat a stale published wwwroot (e.g. missing a newly added JS interop function) as up-to-date.
			if (File.Exists(expectedIndex))
			{
				try
				{
					var wwwrootTime = Directory.GetLastWriteTimeUtc(apiDebugWwwroot);
					var wasmProjDir = Path.GetDirectoryName(wasmProj)!;
					var latestSourceTime = GetLatestSourceWriteTimeUtc(wasmProjDir);
					if (wwwrootTime > latestSourceTime)
					{
						return; // wwwroot is up-to-date
					}
				}
				catch
				{
					// If we can't compare timestamps, republish to be safe
				}
			}

			// Republish: clean and publish WASM to API wwwroot
			var tempFolder =
				Path.Combine(Path.GetTempPath(), "WasmPublish_" + Guid.NewGuid().ToString("n")[..8]);
			if (Directory.Exists(tempFolder))
			{
				Directory.Delete(tempFolder, true);
			}

			if (Directory.Exists(apiDebugWwwroot))
			{
				Directory.Delete(apiDebugWwwroot, true);
			}

			_ = Directory.CreateDirectory(apiDebugWwwroot);

			var localWwwroot = Path.Combine(Directory.GetCurrentDirectory(), "wwwroot");

			// Publish WASM to temp folder
			ProcessStartInfo psi = new("dotnet", $"publish \"{wasmProj}\" -c Release -o \"{tempFolder}\" /p:PublishTrimmed=false")
			{
				WorkingDirectory = solutionDir,
				RedirectStandardOutput = true,
				RedirectStandardError = true,
				UseShellExecute = false
			};
			using Process proc = Process.Start(psi)!;
			var publishStdOutTask = proc.StandardOutput.ReadToEndAsync();
			var publishStdErrTask = proc.StandardError.ReadToEndAsync();
			// Bounded wait — see comment in EnsureWasmPublishedToApiStaticFiles's build step above.
			// A stuck publish here previously could hang the whole test host with no diagnostics.
			if (!proc.WaitForExit(TimeSpan.FromMinutes(10)))
			{
				try { proc.Kill(entireProcessTree: true); } catch { /* best effort */ }
				throw new TimeoutException("WASM publish timed out after 10 minutes and was killed. Check for MSBuild/NuGet lock contention.");
			}

			Console.WriteLine(publishStdOutTask.Result);
			Console.WriteLine(publishStdErrTask.Result);

			if (proc.ExitCode != 0)
			{
				throw new Exception("WASM publish failed — check build output above.");
			}

			// Copy published files to API wwwroot and test project wwwroot
			CopyDirectory(Path.Combine(tempFolder, "wwwroot"), apiDebugWwwroot);
			CopyDirectory(Path.Combine(tempFolder, "wwwroot"), localWwwroot);

			// Ensure index.html exists
			if (!File.Exists(expectedIndex))
			{
				throw new FileNotFoundException($"WASM index.html not found in API wwwroot: {expectedIndex}");
			}
		}

		/// <summary>
		/// Returns the most recent LastWriteTimeUtc among the WASM project's source files
		/// (.cs, .razor, .ts, .js, .css, .json, .csproj), ignoring build output (bin/obj) and node_modules.
		/// Used to detect whether the previously published wwwroot is stale.
		/// </summary>
		private static DateTime GetLatestSourceWriteTimeUtc(string wasmProjDir)
		{
			var latest = DateTime.MinValue;
			var extensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
			{
				".cs", ".razor", ".ts", ".js", ".css", ".json", ".csproj"
			};

			foreach (var file in Directory.EnumerateFiles(wasmProjDir, "*", SearchOption.AllDirectories))
			{
				if (file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase) ||
					file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase) ||
					file.Contains($"{Path.DirectorySeparatorChar}node_modules{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
				{
					continue;
				}

				if (!extensions.Contains(Path.GetExtension(file)))
				{
					continue;
				}

				var writeTime = File.GetLastWriteTimeUtc(file);
				if (writeTime > latest)
				{
					latest = writeTime;
				}
			}

			return latest;
		}

		private static void CopyDirectory(string tempFolder, string apiWwwroot)
		{
			foreach (var dirPath in Directory.GetDirectories(tempFolder, "*", SearchOption.AllDirectories))
			{
				_ = Directory.CreateDirectory(dirPath.Replace(tempFolder, apiWwwroot));
			}

			foreach (var newPath in Directory.GetFiles(tempFolder, "*.*", SearchOption.AllDirectories))
			{
				File.Copy(newPath, newPath.Replace(tempFolder, apiWwwroot), true);
			}
		}

		private static void SeedTestData(IServiceProvider services, ref Microsoft.Data.Sqlite.SqliteConnection connection)
		{
			try
			{
				// Apply all migrations to set up the schema and __EFMigrationsHistory
				using IServiceScope scope = services.CreateScope();
				DatabaseContext dbContext = scope.ServiceProvider.GetRequiredService<DatabaseContext>();
				dbContext.Database.Migrate();

				// Seed all tables via TestDataSeeder (uses shared connection for table listing)
				using IServiceScope scope2 = services.CreateScope();
				DatabaseContext dbContext2 = scope2.ServiceProvider.GetRequiredService<DatabaseContext>();
				TestDataSeeder.Seed(dbContext2);

				// List all tables in the database
				connection!.Open();
				using DbCommand command = connection.CreateCommand();
				command.CommandText = "SELECT name FROM sqlite_master WHERE type='table' ORDER BY name";
				using DbDataReader reader = command.ExecuteReader();
				var tables = new List<string>();
				while (reader.Read())
				{
					var name = reader.GetString(0);
					tables.Add(name);
				}

				Console.WriteLine($"Test data seeded. Tables ({tables.Count}):");
				foreach (var t in tables)
				{
					using DbCommand cmd = connection.CreateCommand();
					cmd.CommandText = $"SELECT COUNT(*) FROM [{t}]";
					var count = cmd.ExecuteScalar();
					Console.WriteLine($"  - {t}: {count} rows");
				}
			}
			catch (Exception ex)
			{
				Console.WriteLine($"Error seeding test data: {ex.Message}");
				Console.WriteLine($"Stack trace: {ex.StackTrace}");
				throw;
			}
		}
	}
}
