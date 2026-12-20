---
applyTo: 'GhostfolioSidekick/**'
---

# GhostfolioSidekick — main sidekick host

The scheduled-work engine that imports broker files, gathers market data, calculates performance, and syncs everything to Ghostfolio. Runs standalone (`dotnet run --project GhostfolioSidekick/GhostfolioSidekick.csproj`) or embedded via `SidekickHost.Build()` — ContainerHost runs it in the same process as the PortfolioViewer API service.

## Scheduling (TimedHostedService)

- One `IHostedService` (`TimedHostedService`) drives a single `PriorityQueue` work loop: tasks run sequentially in `TaskPriority` order and re-enqueue after `ExecutionFrequency`. `ExecutionFrequency == TimeSpan.MaxValue` → run once only.
- New scheduled work = a class implementing `IScheduledWork` (`Priority`, `ExecutionFrequency`, `ExceptionsAreFatal`, `Name`, `MaxRunTime`, `DoWork`), auto-registered by `RegisterAllWithInterface<IScheduledWork>` in `Program.cs` — no manual DI wiring.
- Task state persists in the `Tasks` table (`TaskRun`: `LastUpdate`/`NextSchedule`/`InProgress`/`LastException`); task types that are no longer registered get unscheduled automatically.
- The `ILogger` passed to `DoWork` is a `DatabaseTaskLogger` that persists logs to the DB (visible in the app's task logs) — log through it, not only via `ILogger`.
- `ExceptionsAreFatal: false` → exceptions are logged and the loop continues; `true` → the host crashes. Choose deliberately. `MaxRunTime` enforces a timeout via a linked CTS.
- Reuse the `Frequencies.Hourly`/`Frequencies.Daily` constants for `ExecutionFrequency`.

## DI & data access

- All registration lives in `Program.CreateHostBuilder()`; `RegisterAllWithInterface<T>` also covers `IHoldingStrategy` and `IFileImporter` — new implementations are picked up automatically.
- `DatabaseContext` is scoped via the singleton `DatabaseContextFactory`; never capture a scoped context in a singleton.
- External-data repositories are registered as ordered arrays (`ISymbolMatcher[]`, `IStockPriceRepository[]`) — order is the resolution chain; insert new matchers at the intended position.
- External HTTP goes through `HttpCachingHandler` + `DbBackedCacheService`/`ExternalDataCacheService` — don't bypass the cache for provider calls.

## Configuration

- `IApplicationSettings`/`ApplicationSettings` (Configuration project) + `appsettings.json` (Logging/Kestrel) + environment variables. The `use.crypto.workaround.*` settings are documented in README.md and `IntegrationTests/Files/config.json`.

## Validation before reporting done

1. `dotnet build` — 0 warnings.
2. `GhostfolioSidekick.UnitTests` pass; also `IntegrationTests` when the import/sync pipeline changes.