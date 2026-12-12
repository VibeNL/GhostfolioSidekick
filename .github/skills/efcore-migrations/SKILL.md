---
name: efcore-migrations
description: >
  EF Core migration workflow for the Database project (SQLite). Use when
  adding or changing tables/columns, generating migrations, or validating
  schema changes in GhostfolioSidekick. Triggers on "migration", "schema
  change", "add column/table", "DatabaseContext".
---

# EF Core Migrations (Database project)

Runbook for schema changes to `Database/` (EF Core + SQLite). Hard rule: migrations are generated, never hand-written or hand-edited.

## Runbook
1. Change the model in `Database/` (entities / `DatabaseContext`).
2. Generate from the solution root:
   - `dotnet ef migrations add <Name> --project Database`
3. Inspect what was generated before anything else:
   - Up/Down methods match the intended change (no unintended renames/drops).
   - Snapshot diff contains only your model delta.
   - If wrong: fix the model, delete the bad migration files, regenerate. Never patch generated files.
4. Validate against a temporary SQLite — run `dotnet test --project Database.UnitTests` and `dotnet test --project IntegrationTests`; both exercise the migration chain (apply + rollback paths).
5. `dotnet build` must stay clean (`TreatWarningsAsErrors`).

## Notes
- Apps apply pending migrations at startup — no manual DB update in normal operation; step 4 is the validation path, not a deployment step.
- There is no design-time factory in `Database/`, so don't rely on `dotnet ef database update` against this project for scratch checks — use the test projects (or run an app briefly with a temp DB file).
