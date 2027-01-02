using Microsoft.Playwright;
using PortfolioViewer.WASM.UITests.PageObjects;

namespace PortfolioViewer.WASM.UITests;

/// <summary>
/// Base class for Playwright UI tests. Uses shared browser from BrowserFixture.
/// Creates a new context per test for isolation. Provides login+sync setup and error checking.
/// </summary>
public abstract class PlaywrightTestBase : IAsyncLifetime
{
	protected readonly CustomWebApplicationFactory Fixture;
	protected readonly BrowserFixture BrowserFixture;
	protected string ServerAddress => Fixture.ServerAddress;

	// Screenshot control — set to true to enable step screenshots (default: false for speed)
	// Enable via: CaptureStepScreenshots = true; in test setup
	protected bool CaptureStepScreenshots { get; set; } = false;

	protected IBrowserContext? Context;
	protected IPage? Page;

	protected string ScreenshotDir = string.Empty;
	protected string VideoDir = string.Empty;
	private List<string> _testConsoleLogs = [];
	protected IReadOnlyList<string> TestConsoleLogs => _testConsoleLogs;

	// Lazy-initialized page objects to avoid creating them before Page is available
	private LoginPage? _loginPage;
	private HomePage? _homePage;
	private PriceTargetsPage? _priceTargetsPage;
	private HoldingsPriceTargetsPage? _holdingsPriceTargetsPage;
	protected LoginPage LoginPage => _loginPage ??= new LoginPage(Page!);
	protected HomePage HomePage => _homePage ??= new HomePage(Page!);
	protected PriceTargetsPage PriceTargetsPage => _priceTargetsPage ??= new PriceTargetsPage(Page!);
	protected HoldingsPriceTargetsPage HoldingsPriceTargetsPage => _holdingsPriceTargetsPage ??= new HoldingsPriceTargetsPage(Page!);

	protected static CancellationToken CancellationToken => TestContext.Current?.CancellationToken ?? CancellationToken.None;

	protected PlaywrightTestBase(CustomWebApplicationFactory fixture, BrowserFixture browserFixture)
	{
		Fixture = fixture;
		BrowserFixture = browserFixture;
	}

	public virtual async ValueTask InitializeAsync()
	{
		// Create a new context from the shared browser — no per-test browser startup
		var videoDir = string.Empty;
		var testName = GetCurrentTestName();
		if (!string.IsNullOrEmpty(testName))
		{
			var baseVideoDir = Path.Combine(Directory.GetCurrentDirectory(), "playwright-videos");
			VideoDir = Path.Combine(baseVideoDir, SanitizeFileName(testName));
			Directory.CreateDirectory(VideoDir);
			videoDir = VideoDir;
		}

		Context = await BrowserFixture.CreateContextAsync(videoDir);
		Page = await Context.NewPageAsync();

		ScreenshotDir = Path.Combine(Directory.GetCurrentDirectory(), "playwright-screenshots");
		Directory.CreateDirectory(ScreenshotDir);

		// Capture browser console logs for diagnostics
		Page.Console += (_, msg) =>
		{
			var entry = $"[Browser Console] {msg.Type}: {msg.Text}";
			Console.WriteLine(entry);
			_testConsoleLogs.Add(entry);
		};
	}

	/// <summary>
	/// Captures a screenshot at every test step for debugging.
	/// Only captures if CaptureStepScreenshots is enabled (default: false for speed).
	/// Enable via: CaptureStepScreenshots = true; in test setup.
	/// </summary>
	protected async Task CaptureStepScreenshotAsync(string stepName)
	{
		if (Page == null || !CaptureStepScreenshots) return;

		var timestamp = $"{DateTime.Now:yyyyMMdd-HHmmss-fff}";
		var path = Path.Combine(ScreenshotDir, $"{stepName}-{timestamp}.png");

		try
		{
			await Page.ScreenshotAsync(new PageScreenshotOptions { Path = path, FullPage = true });
			Console.WriteLine($"[Step Screenshot] {stepName} -> {path}");
		}
		catch (Exception ex)
		{
			Console.WriteLine($"[Step Screenshot] Failed for '{stepName}': {ex.Message}");
		}
	}

	/// <summary>
	/// Captures comprehensive failure artifacts: screenshot, HTML, and console logs.
	/// Called automatically from DisposeAsync when TestContext reports a failed test.
	/// </summary>
	protected async Task CaptureFailureArtifacts(string testName)
	{
		if (Page == null) return;

		testName = SanitizeFileName(testName); // Theory display names contain ':' and '"' which are invalid in file names.
		var timestamp = $"{DateTime.Now:yyyyMMdd-HHmmss}";
		var baseName = $"{testName}-failure-{timestamp}";

		// Capture full-page screenshot
		try
		{
			var screenshotPath = Path.Combine(ScreenshotDir, $"{baseName}.png");
			await Page.ScreenshotAsync(new PageScreenshotOptions { Path = screenshotPath, FullPage = true });
			Console.WriteLine($"[Screenshot] Saved to: {screenshotPath}");
		}
		catch (Exception ex)
		{
			Console.WriteLine($"[Screenshot] Failed to capture screenshot: {ex.Message}");
		}

		// Capture HTML source
		try
		{
			var htmlPath = Path.Combine(ScreenshotDir, $"{baseName}.html");
			var html = await Page.ContentAsync();
			await File.WriteAllTextAsync(htmlPath, html, CancellationToken);
			Console.WriteLine($"[HTML] Saved to: {htmlPath}");
		}
		catch (Exception ex)
		{
			Console.WriteLine($"[HTML] Failed to capture HTML: {ex.Message}");
		}

		// Capture console logs to file
		if (TestConsoleLogs.Count > 0)
		{
			try
			{
				var logsPath = Path.Combine(ScreenshotDir, $"{baseName}-console.log");
				await File.WriteAllLinesAsync(logsPath, TestConsoleLogs, CancellationToken);
				Console.WriteLine($"[Console Logs] Saved {TestConsoleLogs.Count} entries to: {logsPath}");
			}
			catch (Exception ex)
			{
				Console.WriteLine($"[Console Logs] Failed to save logs: {ex.Message}");
			}
		}
	}

	/// <summary>
	/// Performs login and syncs data. Called by derived tests before their assertions.
	/// <paramref name="serverAddress"/> overrides the collection factory's address — used by tests that
	/// spin up a dedicated factory instance (e.g. one with the database-transfer endpoint declining)
	/// instead of the shared collection factory.
	/// </summary>
	protected async Task SetupAsync(string? serverAddress = null)
	{
		var address = serverAddress ?? ServerAddress;
		// Track the app-initiated reload (see SettleAppInitiatedReloadAsync). site.js assigns
		// globalThis.forceBlazorReload after load, so intercept via a property trap: the init script
		// runs before site.js on every document, the setter captures the real implementation and the
		// getter hands out a wrapper that flags the request before performing it.
		await Context!.AddInitScriptAsync(
			"""
			(() => {
				let impl = null;
				Object.defineProperty(globalThis, 'forceBlazorReload', {
					configurable: true,
					get() { return async () => { window.__blazorReloadPending = true; if (impl) { await impl(); } }; },
					set(fn) { impl = fn; }
				});
			})();
			""");

		// Screenshot: Before login
		await CaptureStepScreenshotAsync("01-before-login");

		await LoginPage.LoginAsync(address, CustomWebApplicationFactory.TestAccessToken, CancellationToken);
		await LoginPage.WaitForSuccessfulLoginAsync();

		// Screenshot: After login
		await CaptureStepScreenshotAsync("02-after-login");

		await HomePage.WaitForPageLoadAsync(ct: CancellationToken);

		// Screenshot: After home page load
		await CaptureStepScreenshotAsync("03-home-loaded");

		// Click sync and wait for completion (no magic timeouts)
		await HomePage.ClickSyncAndWaitForCompletionAsync(ct: CancellationToken);

		// The first sync completion triggers the app-wide readiness reload (correct production
		// behaviour). Let it settle before the test navigates on.
		await SettleAppInitiatedReloadAsync();

		// Screenshot: After sync
		await CaptureStepScreenshotAsync("04-after-sync");
	}

	/// <summary>
	/// After the first sync completes, the app intentionally reloads itself so the data scope is
	/// re-decided against the now-populated local database (DataReadinessGuard / Home transition).
	/// Poll (bounded) for that reload and wait for the fresh document to load, so the test's
	/// subsequent navigations cannot overlap with it — overlapping navigations fail Playwright with
	/// "Navigation interrupted by another navigation" (the original CI race). If no reload happens
	/// within the window (e.g. the app booted already-synced), simply proceed.
	/// </summary>
	protected async Task SettleAppInitiatedReloadAsync()
	{
		var deadline = DateTime.UtcNow.AddSeconds(10);
		while (DateTime.UtcNow < deadline)
		{
			CancellationToken.ThrowIfCancellationRequested();
			try
			{
				var pending = await Page!.EvaluateAsync<bool>("() => window.__blazorReloadPending === true");
				if (pending)
				{
					// The reload navigation is under way (or just finished): wait for the fresh document.
					await Page!.WaitForLoadStateAsync(LoadState.Load, new PageWaitForLoadStateOptions { Timeout = 30_000 });
					return;
				}
			}
			catch (PlaywrightException)
			{
				// Execution context destroyed: the reload started mid-evaluation. Wait for the new document.
				await Page!.WaitForLoadStateAsync(LoadState.Load, new PageWaitForLoadStateOptions { Timeout = 30_000 });
				return;
			}

			await Task.Delay(250, CancellationToken);
		}
	}

	public virtual async ValueTask DisposeAsync()
	{
		// Automatically capture debugging artifacts (screenshot, HTML, console log) when the test
		// failed. xUnit v3 populates TestContext.Current.TestState before DisposeAsync runs, so this
		// requires no per-test try/catch boilerplate to be "easily debuggable" out of the box.
		try
		{
			var testState = TestContext.Current?.TestState;
			if (testState?.Result == TestResult.Failed)
			{
				var testName = GetCurrentTestName();
				await CaptureFailureArtifacts(string.IsNullOrEmpty(testName) ? "UnknownTest" : testName);
			}
		}
		catch
		{
			// Never let artifact capture prevent test cleanup from completing.
		}

		// Dispose context (isolated per test) but NOT the shared browser
		if (Context != null)
		{
			await Context.CloseAsync();
		}
	}

	private static string GetCurrentTestName()
	{
		try
		{
			var testDisplayName = TestContext.Current?.Test?.TestDisplayName;
			if (!string.IsNullOrEmpty(testDisplayName))
			{
				var lastDotIndex = testDisplayName.LastIndexOf('.');
				return lastDotIndex >= 0 ? testDisplayName[(lastDotIndex + 1)..] : testDisplayName;
			}
		}
		catch
		{
			// If we can't get the test name, return empty string
		}

		return string.Empty;
	}

	private static string SanitizeFileName(string fileName)
	{
		// Fixed set (not Path.GetInvalidFileNameChars, which is platform-dependent and misses these on Linux CI):
		// GitHub artifact upload rejects " : < > | * ? CR LF in file paths on all platforms.
		var invalid = new[] { '"', ':', '<', '>', '|', '*', '?', '\r', '\n', '/', '\\' };
		var sanitized = string.Join("_", fileName.Split(invalid, StringSplitOptions.RemoveEmptyEntries));

		if (sanitized.Length > 100)
		{
			sanitized = sanitized[..100];
		}

		return sanitized;
	}
}
