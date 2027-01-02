---
name: uitest
description: >
  GhostfolioSidekick UI test execution and triage skill for
  PortfolioViewer.WASM.UITests (Playwright + xUnit). Use when user asks
  to run UI tests, debug Playwright failures, add/adjust UI tests, or
  investigate page-level regressions in PortfolioViewer.
---

Run and maintain UI tests for GhostfolioSidekick with repo-specific workflow.

## Scope

Primary target:
- `PortfolioViewer/PortfolioViewer.WASM.UITests`

Core files/patterns:
- `PlaywrightTestBase.cs` for browser lifecycle, login + sync setup, screenshots/videos, console logging. `DisposeAsync` automatically captures failure artifacts (screenshot/HTML/console log) using `TestContext.Current.TestState.Result` — no per-test try/catch needed.
- `CustomWebApplicationFactory.cs` for Kestrel host, file-based SQLite (unique temp path per factory), seeded data, WASM publish-to-wwwroot bootstrap. The `dotnet build`/`dotnet publish` child processes use **bounded** `WaitForExit(TimeSpan)` (5min/10min) with `Kill(entireProcessTree: true)` on timeout — never revert to unbounded `WaitForExit()`, that previously caused whole-test-host hangs (see hangdump files historically found under `TestResults/`).
- `WebApplicationFactoryCollection.cs` defines the collection model: a serial `WebApplicationFactory` collection (DisableParallelization, for auth/gating tests) plus two parallel collections (`UITests-Parallel-1/2`) that run concurrently. Safety rests on per-factory isolation: unique file-based SQLite path per factory (`Guid`), per-instance cached server address (dynamic port), a `lock`-gated once-publish for WASM and `Interlocked` one-shot artifact cleanup. Keep new test classes in an existing collection; do not add a third parallel collection without re-validating the shared-factory guards.
- `PageObjects/BasePageObject.cs` for shared `WaitForPageLoadAsync` (any stable state visible → loading spinner gone; delegates to `PageRenderAssertions.WaitForStableStateAsync`; waits are wrapped in `.WaitAsync(ct)` for cancellation responsiveness), `ExecuteWithErrorCheckAsync` (auto Blazor error check), `CheckForBlazorErrorAsync`.
- `PageRenderAssertions.cs` (test project root) — shared helper for the common "page rendered" tri-state assertion (`AssertRendered(pageName, hasRows, isEmpty, hasError)`) and `AssertSeededSymbolsWhenRowsPresentAsync(...)` for tightening checks against `TestDataSeeder` data only when rows are actually present. **Use these instead of copy-pasting `Assert.True(hasRows || isEmpty || hasError, ...)` blocks.**
- `PageObjects/*` for page objects — all use `NavigateDirectAsync(string? relativePath = null, CancellationToken ct = default)`.
- Flaky-tolerant tests: plain `[Fact]` + body `Assert.True(await TestRetry.RunAsync(MyTest_Runnable), "...");` (helper in `Tools/TestUtilities/TestRetry.cs`, `using GhostfolioSidekick.Tools.TestUtilities;`) — retries up to 3 attempts, rethrows the exception of the final failed attempt; the `Assert.True` keeps the test method assertion-bearing (Sonar S2699). **No xRetry dependency.**

## Trigger

Use this skill when user asks any of:
- "run UI tests", "run Playwright tests", "UITest", "UI regression"
- "debug failing PortfolioViewer page test"
- "add UI test for page X"
- "why does Playwright test fail/flaky"

## Runbook

1. Ensure Playwright browsers installed (if first run or browser missing):
   - Build test project so script exists:
     - `dotnet build PortfolioViewer\PortfolioViewer.WASM.UITests\PortfolioViewer.WASM.UITests.csproj`
   - Install browsers:
     - `pwsh PortfolioViewer\PortfolioViewer.WASM.UITests\bin\Debug\net11.0\playwright.ps1 install`

2. Run focused UI tests first:
   - `dotnet test --project PortfolioViewer\PortfolioViewer.WASM.UITests\PortfolioViewer.WASM.UITests.csproj --filter "<pattern>"`

3. Run full UI suite if needed:
   - `dotnet test --project PortfolioViewer\PortfolioViewer.WASM.UITests\PortfolioViewer.WASM.UITests.csproj`

4. Triage failures with artifacts:
   - Screenshots: `playwright-screenshots/`
   - Videos: `playwright-videos/<TestName>/`
   - Browser console lines prefixed `[Browser Console]`
   - HTML + console log capture from `CaptureFailureArtifacts()`

5. Debug/verify with screenshots:
   - Open newest `*-error-*.png` first for failed test.
   - Compare screenshot with expected page state after `SetupAsync()` (logged-in, sync complete, page title/primary widget visible).
   - If selector assertion fails, verify target element exists in screenshot before changing waits/selectors.
   - If screenshot shows blank/partial render, correlate with `[Browser Console]` errors and `#blazor-error-ui`.
   - Keep screenshot path in failure summary so repro/debug starts from same visual state.

## Standalone live verification (optional, stronger evidence)

UITests already run the real API host + real browser in-process. When you need to verify the **actual deployment path** (the standalone ApiService `.exe` serving the staged WASM client from its own wwwroot), do this instead of building an ad-hoc harness:

1. `dotnet build PortfolioViewer\PortfolioViewer.ApiService` — the `StageWasmClientForApiService` target publishes the WASM client into the project's wwwroot.
2. Run `bin\Debug\net11.0\GhostfolioSidekick.PortfolioViewer.ApiService.exe` with:
   - `WorkingDirectory` = the exe's directory (ApiService resolves wwwroot from `Directory.GetCurrentDirectory()` — running it from anywhere else serves no SPA).
   - `DATABASE_PATH` = a temp dir (ApiService reads `BackupDatabaseFilePath` → `<dir>\ghostfolio_backup.db`; seed that exact file).
   - `GHOSTFOLIO_ACCESTOKEN` = a test token (note the env-var spelling — `ACCESTOKEN`).
   - `ASPNETCORE_URLS` = e.g. `http://127.0.0.1:5199`.
3. Seed the DB via `DatabaseContext` + `Database.Migrate()` + minimal entities (Platform, Account, SymbolProfiles, Holdings with profiles, CalculatedSnapshots on one date) — mirror `TestDataSeeder` in the UITests project.
4. Drive a real browser (Microsoft.Playwright, same version as `Directory.Packages.props`): log in via the `/login` form, then `localStorage.removeItem('lastSyncTime')` + reload to simulate "never synced"; gated pages must then show the server-data banner with real server rows, never the not-synced gate.
5. Gotchas learned the hard way: redirect the child process's stdout/stderr **before** `BeginOutputReadLine()` (unredirected → the call throws and the un-killed child orphans, holding the port and the pipe); always kill the child in a `finally` guarded for "never started".

Evidence to capture: banner text, rendered row count, `/api/data/holdings` payload, and EF lazy-load queries (`SELECT ... FROM SymbolProfiles WHERE HoldingId = @p`) in the API log.

## Authoring Rules

- Reuse `PlaywrightTestBase` and call `SetupAsync()` unless test intentionally targets pre-login behavior.
- Prefer page objects under `PageObjects/`; avoid raw selectors in test classes unless truly one-off.
- Add stable waits (`WaitForSelectorAsync`, `WaitForURLAsync`) over sleeps/timeouts.
- Keep assertions behavior-focused (visible state, no error UI, expected records loaded).
- Preserve the collection fixture model (serial `WebApplicationFactory` + two parallel collections). `SetupAsync` waits for the app-initiated post-sync reload to settle (via the `forceBlazorReload` init-script trap + `SettleAppInitiatedReloadAsync`) — tests that sync must keep that wait, or their navigations race the reload ("Navigation interrupted by another navigation"). Fast-feedback iteration: set `GHOSTFOLIO_TEST_RETRY_ATTEMPTS=1` to skip the 3× retry on failures.
- Use `base.WaitForPageLoadAsync([selectors], timeout, ct)` from `BasePageObject` (or `PageRenderAssertions.WaitForStableStateAsync(page, [selectors], timeout, ct)` outside page objects) — it waits for any stable state selector then confirms the loading spinner is gone.
- Use `ExecuteWithErrorCheckAsync()` for navigation actions to auto-catch Blazor errors.
- All page objects use `NavigateDirectAsync(string? relativePath = null, CancellationToken ct = default)` — pass full URL for absolute paths.
- In test env, pages may render `.alert-danger` when Ghostfolio API is not configured — assertions must accept error state as valid render.
- Use `PageRenderAssertions.AssertRendered(...)` for the rows/empty/error tri-state check instead of a new inline `Assert.True(hasRows || isEmpty || hasError, ...)`. Use `PageRenderAssertions.AssertSeededSymbolsWhenRowsPresentAsync(...)` to verify specific `TestDataSeeder` symbols only when `hasRows` is true.
- Always use interpolated strings (`$"...{variable}"`) in assertion messages — a plain non-interpolated string containing `{variable}` silently prints the literal text and hides the actual failure value. Double-check this when writing/reviewing new assertions.
- Any new child `Process.Start(...)` usage (e.g. build/publish helpers) must use a bounded `WaitForExit(TimeSpan)` with a kill-on-timeout fallback — never an unbounded `WaitForExit()`, since a stuck child process hangs the entire test host with no diagnostics.
- For multi-route flows *after* the initial hard `GotoAsync` that boots the WASM app, navigate client-side instead of calling `Page.GotoAsync` per route: each Goto restarts the whole Blazor WASM app (~10s boot), while dispatching an internal anchor click via `EvaluateAsync` and waiting for `window.location.pathname` keeps the same runtime (see `ViewportRenderingTests.NavigateToRouteAsync`).

## Hang Debugging

If a test run hangs or you find `*.hangdump.dmp` files under `TestResults/`:
1. Check `CustomWebApplicationFactory.EnsureWasmPublishedToApiStaticFiles` first — the `dotnet build`/`dotnet publish` child processes are the most likely culprit for a full test-host hang since they run once per test process startup.
2. Confirm those calls still use bounded `WaitForExit(TimeSpan)` + `Kill(entireProcessTree: true)` (do not let a regression reintroduce unbounded `WaitForExit()`).
3. Check for MSBuild server/NuGet lock contention (a second `dotnet build` running concurrently, e.g. from the IDE) as a common external cause.
4. Failure artifacts (screenshot/HTML/console log) are captured automatically on test failure via `PlaywrightTestBase.DisposeAsync` — no extra wiring needed; just look in `playwright-screenshots/` for `*-failure-*` and `*-error-*` files.
5. `TestResults/` and `playwright-screenshots|videos/` are gitignored — delete stale local copies freely, they are never meant to be committed.

## Investigation Checklist

When UI test fails, check in order:
1. API host bootstrapped (`CustomWebApplicationFactory` started, dynamic URL assigned).
2. WASM static files published/copied to API `wwwroot`.
3. Login path/token flow (`LoginPage`, test token, auth health endpoint).
4. Sync completion gate (Sync button enabled again).
5. Screenshot evidence from `playwright-screenshots/` (actual visible UI state).
6. Page-specific selectors and expected seeded data (`TestDataSeeder`).
7. Blazor error UI presence (`#blazor-error-ui`).
8. `WaitForPageLoadAsync` timeout — check if page renders error state (`.alert-danger`) instead of expected selectors.

## Boundaries

- This skill handles UI-test execution, debugging, and UI-test code changes only.
- Do not change unrelated backend/domain logic unless UI failure root-cause requires minimal coupled fix.
