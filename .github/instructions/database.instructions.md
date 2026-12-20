---
applyTo: 'Database/**'
---

# Database — EF Core + SQLite conventions

- Context: `DatabaseContext`; migrations in `Migrations/` (excluded from SonarQube). Apps apply pending migrations at startup — no manual DB update in normal operation.

## Migrations (hard rules)
1. ALWAYS generate with `dotnet ef migrations add <Name> --project Database`. NEVER hand-write or manually edit migration files.
2. After generating, verify the Up/Down methods and snapshot diff match the intended model change; if not, fix the model and regenerate — don't patch generated files.
3. Validate before reporting done: run `Database.UnitTests` and `IntegrationTests` (they exercise the migration chain against a temporary SQLite). See the **efcore-migrations** skill for the full runbook.

## Validation
- `dotnet build` — 0 warnings (`TreatWarningsAsErrors`).
