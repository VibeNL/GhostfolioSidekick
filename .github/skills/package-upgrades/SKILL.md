---
name: package-upgrades
description: >
  NuGet upgrade runbook for GhostfolioSidekick using central package
  management (Directory.Packages.props): audit, risk-tier, bump,
  consolidate, validate, security scan. Use for "upgrade packages",
  "update dependencies", "bump versions", or vulnerability cleanup.
---

# Package Upgrades (NuGet / Central Package Management)

All versions are pinned centrally in `Directory.Packages.props` (`ManagePackageVersionsCentrally=true`) — `.csproj` files hold version-less `<PackageReference>` entries only, so **edit `Directory.Packages.props`, never per-project versions** (`dotnet add package --version` does not work under CPM).

## Runbook
1. **Audit** — .NET 11 quirk: solution-level `dotnet list package --outdated` fails; run it **per project directory**. The same "Sequence contains no matching element" crash can hit individual projects too — for those, fall back to the NuGet flatcontainer index (`Invoke-RestMethod https://api.nuget.org/v3-flatcontainer/<pkg>/index.json`). Completeness invariant: every pin in `Directory.Packages.props` must be accounted for (update row or "no updates" section) before concluding anything.
2. **Risk-tier** — Tier 1 patch/minor (batch), Tier 2 major (one at a time, verify between each), Tier 3 manual review (.NET runtime/SDK, EF Core majors, multi-major jumps like `Aspire.Hosting.*` which forced CLI-bundle + ASPIRE012/013 migrations).
3. **Upgrade** — bump in `Directory.Packages.props`, then `dotnet restore` + `dotnet workload restore`. Show old → new for every bumped package (`git diff Directory.Packages.props`). Version-locked families (`Aspire.Hosting.*`, `Microsoft.EntityFrameworkCore.*`) bump together. Read the file's comments first: pins marked deferred/hold stay put unless explicitly overridden or the upstream issue is confirmed fixed.
4. **Consolidate** — verify no per-project version overrides remain: grep all `.csproj` files for `<PackageReference` entries carrying an inline `Version=` attribute — must return nothing; confirm one resolved version per upgraded package across projects.
5. **Validate** — `dotnet build` (0 errors, 0 warnings — fix root causes, never suppress) then full `dotnet test`, all green.
6. **Security** — per project: `dotnet list package --vulnerable --include-transitive` and `--deprecated`; both must be clean (fix by upgrading back in step 3).
7. **Commit & push** — on a dedicated branch (`package-upgrades-YYYYMMDD`, never the default branch): `chore(deps): upgrade NuGet packages` with package names + version ranges in the body; note breaking changes addressed.

## Boundaries
- NuGet only (not OS/Node/Playwright); no application logic changes beyond compatibility fixes.
- If a major bump needs extensive refactoring, flag it and recommend deferring rather than forcing it through.
