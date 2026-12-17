using Microsoft.Playwright;

namespace PortfolioViewer.WASM.UITests;

/// <summary>
/// The AI chat tests need WebGPU, a multi-GB model download and minutes of inference, so they only run on a developer machine:
/// set GHOSTFOLIO_AI_UITESTS=1. They never run on CI, even when the variable is set.
/// </summary>
public static class AiUiTestGate
{
	public const string EnvironmentVariable = "GHOSTFOLIO_AI_UITESTS";

	public const string SkipReason = $"AI UI tests only run on a dev machine (set {EnvironmentVariable}=1; never on CI).";

	public static bool Enabled =>
		Environment.GetEnvironmentVariable(EnvironmentVariable) == "1" &&
		string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CI")) &&
		string.IsNullOrEmpty(Environment.GetEnvironmentVariable("GITHUB_ACTIONS"));
}

[Collection("WebApplicationFactory")]
public class AiChatTests(CustomWebApplicationFactory fixture, BrowserFixture browserFixture) : PlaywrightTestBase(fixture, browserFixture)
{
	private static readonly TimeSpan ModelLoadTimeout = TimeSpan.FromMinutes(15);
	private static readonly TimeSpan AnswerTimeout = TimeSpan.FromMinutes(5);

	private IPlaywright? gpuPlaywright;
	private IBrowser? gpuBrowser;

	public override async ValueTask InitializeAsync()
	{
		await base.InitializeAsync();

		if (!AiUiTestGate.Enabled)
		{
			return;
		}

		// The shared browser has no WebGPU: use a dedicated Chromium with GPU flags for the model.
		gpuPlaywright = await Playwright.CreateAsync();
		gpuBrowser = await gpuPlaywright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions
		{
			Headless = true,
			Args = ["--enable-unsafe-webgpu", "--enable-webgpu-developer-features", "--ignore-gpu-blocklist", "--enable-features=Vulkan"]
		});

		await Context!.CloseAsync();
		Context = await gpuBrowser.NewContextAsync(new BrowserNewContextOptions
		{
			ViewportSize = new ViewportSize { Width = 1280, Height = 900 },
			RecordVideoDir = VideoDir
		});
		Page = await Context.NewPageAsync();
		Page.Console += (_, msg) => Console.WriteLine($"[Browser Console] {msg.Type}: {msg.Text}");
	}

	public override async ValueTask DisposeAsync()
	{
		await base.DisposeAsync();

		if (gpuBrowser != null)
		{
			await gpuBrowser.CloseAsync();
		}

		gpuPlaywright?.Dispose();
	}

	[Fact(SkipUnless = nameof(AiUiTestGate.Enabled), SkipType = typeof(AiUiTestGate), Skip = AiUiTestGate.SkipReason)]
	public async Task Chat_ShouldAnswerPlainQuestion_WithoutLeakingToolJson()
	{
		await OpenChatAndWaitForModelAsync();

		var answer = await AskAsync("Say hello in one short sentence.");

		AssertHealthyAnswer(answer);
	}

	[Fact(SkipUnless = nameof(AiUiTestGate.Enabled), SkipType = typeof(AiUiTestGate), Skip = AiUiTestGate.SkipReason)]
	public async Task Chat_ShouldUsePortfolioTool_AndAnswerFromSeededData()
	{
		await OpenChatAndWaitForModelAsync();

		var answer = await AskAsync("What are my current holdings? Use the portfolio tools and list the symbols.");

		AssertHealthyAnswer(answer);
		Assert.True(
			new[] { "AAPL", "GOOGL", "BTC", "VTI" }.Any(s => answer.Contains(s, StringComparison.OrdinalIgnoreCase)),
			$"Answer should mention at least one seeded symbol, but was: {answer}");
	}

	private async Task OpenChatAndWaitForModelAsync()
	{
		await SetupAsync();

		var hasWebGpu = await Page!.EvaluateAsync<bool>("() => !!navigator.gpu");
		Assert.True(hasWebGpu, "WebGPU is not available in the test browser; check GPU drivers/flags.");

		await Page.ClickAsync("#chat-button");
		await Page.WaitForSelectorAsync("#chat-input", new PageWaitForSelectorOptions
		{
			State = WaitForSelectorState.Visible,
			Timeout = (float)ModelLoadTimeout.TotalMilliseconds
		});
	}

	private async Task<string> AskAsync(string question)
	{
		await Page!.FillAsync("#chat-input", question);
		await Page.ClickAsync("#send-button");

		// The first sent message triggers the model download/load; while it runs the input area is replaced by the loading panel.
		await Page.WaitForSelectorAsync("#chat-input", new PageWaitForSelectorOptions
		{
			State = WaitForSelectorState.Visible,
			Timeout = (float)ModelLoadTimeout.TotalMilliseconds
		});

		// The input and button are disabled while the bot is busy: wait until it is done.
		await Page.WaitForFunctionAsync(
			"() => { const b = document.querySelector('#send-button'); return b && !b.disabled; }",
			null,
			new PageWaitForFunctionOptions { Timeout = (float)AnswerTimeout.TotalMilliseconds });

		var bubbles = await Page.Locator("#chat-messages > div").AllInnerTextsAsync();
		var last = bubbles.LastOrDefault(b => !b.StartsWith("User:", StringComparison.Ordinal)) ?? string.Empty;
		return last.Trim();
	}

	private static void AssertHealthyAnswer(string answer)
	{
		Assert.False(string.IsNullOrWhiteSpace(answer), "The assistant returned an empty answer.");
		Assert.DoesNotContain("Error:", answer, StringComparison.Ordinal);
		Assert.DoesNotContain("tool_calls", answer, StringComparison.Ordinal);
	}
}
