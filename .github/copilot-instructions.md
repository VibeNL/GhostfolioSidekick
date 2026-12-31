# GhostfolioSidekick - Copilot Instructions

## Repository Overview

**GhostfolioSidekick**: .NET 11.0 sidecar for [Ghostfolio](https://github.com/ghostfolio/ghostfolio) (wealth mgmt platform). Contains:

1. **GhostfolioSidekick** - Docker container, auto-imports broker/crypto transactions to Ghostfolio hourly
2. **PortfolioViewer** - Blazor WebAssembly + .NET Aspire for portfolio analysis/visualization
3. **AI Components** - Microsoft.Agents.AI agents/tools + WebLLM chat client + optional server-side inference proxy
4. **Supporting Libraries** - Parsers, DB, API integrations, utilities

**Size**: 44 projects, single solution  
**Lang**: C# 15.0  
**Framework**: .NET 11.0  
**Tech**: Blazor WebAssembly, .NET Aspire, EF Core, Playwright (UI testing), xUnit

## Build & Validation

### Prerequisites

- **.NET 11 SDK** (11.0.100+)
- **WASM workload**: `dotnet workload install wasm-tools` before first build
- **Playwright**: Browsers must be installed before the first UI test run (see Testing below)
- **Node.js**: TypeScript + Playwright

### Build Commands

Build all 44 projects:
```bash
dotnet build
```
**Expected**: Succeeds (~15-40s incremental), **15 pre-existing WASM0001 warnings OK** (SQLitePCLRaw `e_sqlite3` native/varargs functions, emitted by the WASM SDK for PortfolioViewer.WASM/ApiService — MSBuild task warnings, not compiler warnings). The exact baseline count drifts with dependency updates — treat any *new* warning class as a regression. Compiler/analyzer warnings = errors via `Directory.Build.props` `<TreatWarningsAsErrors>true</TreatWarningsAsErrors>`.

**Important**: Run `dotnet workload restore` after clone or if WASM builds fail.

### Testing

**Run all tests**:
```bash
dotnet test
```
**Tests with coverage** (CI):
```bash
dotnet tool install --global dotnet-coverage
dotnet-coverage collect "dotnet test" -f xml -o "coverage.xml"
```
**Install Playwright browsers** (before UI tests):
```bash
# Install for all test projects
find . -type f -name 'playwright.ps1' | while read script; do
  pwsh "$script" install
done

# Or on Windows PowerShell:
Get-ChildItem -Recurse -Include "playwright.ps1" | ForEach-Object { pwsh $_.FullName install }
```
**Test Projects**: `*.UnitTests` suffix + integration tests:
- `PortfolioViewer.WASM.UITests` - Playwright UI tests (screenshots/videos on failure)
- `IntegrationTests` - General integration tests

**Expected local baseline**: `Test run summary: Passed!` with **2 skipped** (GPU-gated AI chat tests). `[Browser Console]` noise is pre-existing, not a failure: EF migration warnings ("cannot be executed in a transaction"), SQLite "no such table" during seeding, and `Wake Lock permission request denied`.

### Running the Application

**Development (Aspire AppHost)**:
```bash
dotnet run --project PortfolioViewer/PortfolioViewer.AppHost/PortfolioViewer.AppHost.csproj
```
Launches Aspire dashboard + API service + Blazor WASM client.

**GhostfolioSidekick Console App**:
```bash
dotnet run --project GhostfolioSidekick/GhostfolioSidekick.csproj
```

**Container Host (unified single-process host used by the Docker image)**:
```bash
dotnet run --project ContainerHost/ContainerHost.csproj
```
Runs API service + sidekick importer in one process.

**Docker Build** (see `Dockerfile`):
- Multi-stage build
- Installs Node.js + wasm-tools (build stage); final image is Ubuntu chiseled (distroless, no shell)
- Builds ContainerHost (unified API service + sidekick host), PortfolioViewer.WASM
- Platform-specific via `TARGETARCH`

## Project Layout & Architecture

### Repository Structure

```text
/
├── .github/workflows/docker-publish.yml    # Main CI/CD pipeline
├── Directory.Build.props                   # TreatWarningsAsErrors=true for entire solution
├── .editorconfig                          # Code style: tabs, CRLF, charset=utf-8
├── Dockerfile                             # Multi-stage build for production
├── GhostfolioSidekick.slnx               # Solution file (XML format)
│
├── GhostfolioSidekick/                   # Main console application (entry point)
├── ContainerHost/                        # Unified single-process host (API service + sidekick; Docker image entry)
├── PortfolioViewer/                      # Blazor WASM viewer application
│   ├── PortfolioViewer.AppHost/         # .NET Aspire orchestration (Program.cs is entry point)
│   ├── PortfolioViewer.WASM/            # Blazor WebAssembly client (uses Aspire4Wasm)
│   ├── PortfolioViewer.WASM.Data/       # Data services, models, and EF Core logic
│   ├── PortfolioViewer.ApiService/      # Backend API service
│   ├── PortfolioViewer.Common/          # Shared types
│   ├── PortfolioViewer.ServiceDefaults/ # Aspire service defaults
│   ├── PortfolioViewer.WASM.AI/         # AI integration (WebLLM chat)
│   └── *UnitTests/                      # Test projects (xUnit)
│
├── AI/                                   # AI components (Microsoft.Agents.AI)
│   ├── AI.Common/                       # Shared abstractions (chat client, tool provider)
│   ├── AI.Functions/                    # Agent tools/functions
│   └── AI.Agents/                       # Orchestration + agent factory
│
├── Database/                            # Entity Framework Core with SQLite
├── GhostfolioAPI/                       # Client for Ghostfolio REST API
├── Parsers/                             # Transaction parsers for various brokers
├── Model/                               # Domain models
├── Configuration/                       # Configuration management (JSON-based)
├── ExternalDataProvider/                # Yahoo, CoinGecko, DividendMax integrations
├── PerformanceCalculations/             # Portfolio performance calculations
├── Cryptocurrency/                      # Crypto-specific logic
├── Utilities/                           # Common utilities
├── Tools/                               # Utility tools (ScraperUtilities)
└── <Area>.UnitTests/                    # xUnit test project per area (top level, e.g. Parsers.UnitTests)
```

### Key Architectural Patterns

1. **Blazor WebAssembly + .NET Aspire**: PortfolioViewer uses Aspire for orchestration (`PortfolioViewer.AppHost`). WASM client ↔ `PortfolioViewer.ApiService` backend.

2. **EF Core + SQLite**: All DB ops via `Database/DatabaseContext`. Migrations in `Database/Migrations/` (excluded from SonarQube).

3. **Repository Pattern**: DB access via `Database.Repository` interfaces.

4. **Parser Strategy Pattern**: Broker/exchange parsers in `Parsers/` (e.g., Trading212, DeGiro, ScalableCapital).

5. **Config via JSON**: `Configuration/` project. JSON maps currencies, symbols, accounts.

### Important Configuration Files

- **`.editorconfig`**: Tabs (size 4), CRLF, UTF-8. Follow strictly.
- **`Directory.Build.props`**: `TreatWarningsAsErrors=true` globally - warnings block builds.
- **`Directory.Packages.props`**: Central package management — all dependency versions live here; never inline `Version=` in `.csproj`.
- **`GlobalSuppressions.cs`**: Code analysis suppressions (root).
- **`appsettings.json`**: Settings in `GhostfolioSidekick/` + `PortfolioViewer.ApiService/`.

### Project-Specific Instruction Files

Area-specific conventions live in path-filtered instruction files under `.github/instructions/` (each scoped to its area via `applyTo`) — read the relevant one before working in that area:

- `.github/instructions/ghostfolio-sidekick-host.instructions.md` — main host: scheduled-task pipeline, DI, configuration
- `.github/instructions/database.instructions.md` — EF Core + SQLite migration hard rules and validation
- `.github/instructions/parsers.instructions.md` — broker parser strategy pattern, fixtures, validation
- `.github/instructions/ai.instructions.md` — Microsoft.Agents.AI stack conventions
- `.github/instructions/portfolioviewer-apiservice.instructions.md` — backend: pipeline order, gRPC-Web, AI inference proxy
- `.github/instructions/portfolioviewer-wasm.instructions.md` — Blazor WASM client conventions (CSS placement, gotchas)

### Database & Migrations

- **DB**: SQLite via EF Core 10.0
- **Migrations**: `Database/Migrations/`
- **Context**: `DatabaseContext` in `Database/`
- **Add Migration**: `dotnet ef migrations add <name> --project Database`
- **CRITICAL**: Always use `dotnet ef migrations add` for EF Core migrations. Never manually write migration files — the tooling generates correct snapshot diffs, rename operations, and Down methods. After adding, verify the generated migration matches the model state.
- **Skill**: `efcore-migrations` holds the full migration runbook (generate → verify snapshot → tests).
- **Update DB**: Apps handle migrations at startup

### Testing Infrastructure

- **Framework**: xUnit
- **UI Testing**: Playwright for `PortfolioViewer.WASM.UITests`
- **Playwright Setup**: `pwsh <test-project>/bin/Debug/net11.0/playwright.ps1 install` before first UI run
- **Mocking**: Moq + custom fixtures (`*UnitTests/`)
- **Test Output**: Screenshots (`playwright-screenshots/`) + videos (`playwright-videos/`) captured per test
  - Each test gets its own video directory: `playwright-videos/<TestName>/`
  - Videos recorded via `BrowserNewContextOptions.RecordVideoDir`
  - Error state capture: `CaptureFailureArtifacts()` saves screenshot + full HTML + console logs on failure
  - Browser console logs captured and printed: `[Browser Console] <type>: <text>`
  - Debug screenshots available in bin directory for failing tests

## CI/CD Pipeline (.github/workflows/docker-publish.yml)

Runs on: push to `master`, PRs to `master`, manual dispatch.

**Workflow Steps**:

1. **Checkout**: Full history (`fetch-depth: 0`)
2. **Setup**: JDK 21, .NET 11, WASM workload
3. **Install Playwright**: `npx playwright install` + per-project via `playwright.ps1`
4. **Install Tools**: `dotnet-sonarscanner`, `dotnet-coverage` (global)
5. **Build**: `dotnet build` (no errors)
6. **Test**: `dotnet-coverage collect "dotnet test" -f xml -o "coverage.xml"`
7. **SonarCloud**: Upload coverage + static analysis (needs `SONAR_TOKEN`)
8. **Artifacts**: Coverage, Playwright screenshots/videos
9. **Security Scans** (publish): Deprecated/vuln packages, OSV scanner

**CI Notes**:
- Tests run after Playwright install across all test projects
- WASM: `dotnet workload restore`
- SonarCloud: `VibeNL_GhostfolioSidekick` (org: `vibenl`)
- If the `gh` CLI is not authenticated, fall back to the public GitHub REST API (`Invoke-RestMethod` with a `User-Agent` header) for check-runs/PR status.

## Coding Standards & Conventions

### Style

- **Indentation**: TABS (not spaces), width 4
- **Line Endings**: CRLF
- **Charset**: UTF-8
- **Naming**: PascalCase types/methods, interfaces start `I`
- **Nullability**: `<Nullable>enable</Nullable>`
- **Implicit Usings**: `<ImplicitUsings>enable</ImplicitUsings>`
- **Curly Brackets**: Always for single-line ifs

### Project Naming

Assemblies: `GhostfolioSidekick.<ProjectName>`
- Via `<AssemblyName>GhostfolioSidekick.$(MSBuildProjectName)</AssemblyName>`
- Namespace: `GhostfolioSidekick.<ProjectName.Replace(" ", "_")>`

### Code Quality

- **Production-Ready**: SOLID, DRY, YAGNI, best practices
- **Verify**: After every code change, run `dotnet build` (verify compilation) and `dotnet test` (verify all tests pass) before marking a task complete.
- **Post-change review**: After every code change, run the `code-reviewer` subagent on all uncommitted changes (see `.github/AGENTS.md`) and do not report the work as complete without its APPROVE.
- **Warnings = Errors**: ALL warnings resolved before commit
- **SonarCloud**: Pass quality gate (README.md badge); before reporting PR work done, confirm 0 new issues per `.github/AGENTS.md`
- **Exclusions**: JS + generated code excluded (`<SonarQubeSetting>` in `.csproj`)

## Common Workarounds & Gotchas

1. **WASM Build**: WASM errors → run `dotnet workload restore`
2. **Playwright**: UI test browser errors → `playwright.ps1 install` in test project bin
3. **DB Migrations**: Auto at startup. No manual `dotnet ef database update` unless dev migrations.
4. **Crypto**: `use.crypto.workaround.*` settings handle dust/staking edge cases (see README.md)
5. **Symbol Matching**: `GhostfolioAPI/GhostfolioSymbolMatcher.cs` has TODOs for improvements
6. **Line Endings**: CRLF. Git may convert. Respect `.gitattributes`.
7. **TypeScript**: e.g., `PortfolioViewer.WASM/wwwroot/js/site.ts` compiled via MSBuild + `Microsoft.TypeScript.MSBuild`
8. **Blazor WASM HttpClient handlers**: Register `DelegatingHandler`s with `.AddHttpMessageHandler(...)`, never `.ConfigurePrimaryHttpMessageHandler(...)` — the primary handler is the innermost link of the chain, and a `DelegatingHandler` there has a null `InnerHandler`, so every request throws before any network I/O (this broke the "ai-server" bearer-token client).
9. **WASM exception text**: In Blazor WASM, .NET exception messages can surface as raw SR resource keys (e.g., `net_http_handler_not_assigned`) instead of human-readable text — decode them via dotnet/runtime `Strings.resx` before debugging.
10. **BL0012**: Don't call `StateHasChanged()` at the end of async event handlers — Blazor re-renders automatically, and with TreatWarningsAsErrors it becomes a build error.
11. **Stale reads**: Re-read files before editing if time has passed or new commits may have landed (verify against current HEAD).

## Validation Checklist

Before submit:

1. ✅ `dotnet build` - 0 errors, no new warnings beyond the 15 WASM0001 baseline
2. ✅ `dotnet test` - all pass (2 GPU-gated skips OK)
3. ✅ `.editorconfig` - tabs, CRLF, UTF-8
4. ✅ WASM changes → `dotnet workload restore`
5. ✅ UI changes → consider Playwright tests
6. ✅ New deps → .NET 11.0 compatible
7. ✅ Code matches patterns (repo pattern, DI, etc.)
8. ✅ DB changes → add migrations, test apply/rollback
9. ✅ Code changes → `code-reviewer` subagent APPROVE (see `.github/AGENTS.md`)
10. ✅ PR work → 0 new SonarCloud issues (see `.github/AGENTS.md`)

## Additional Resources

- **README.md**: Setup, config format, supported brokers
- **Documentation/Parsers/**: Parser docs
- **Skills** (`.github/skills/`): on-demand runbooks — `uitest`, `efcore-migrations`, `package-upgrades`, `new-broker-parser`
- **GitHub Workflow**: `.github/workflows/docker-publish.yml` - definitive build/deploy
- **Dockerfile**: Prod deploy; ContainerHost runs API service + sidekick in one process (chiseled runtime image)

---

**Trust these**: Search more only if incomplete or conflicts with repo state. Comprehensive + validated against repo + CI.
