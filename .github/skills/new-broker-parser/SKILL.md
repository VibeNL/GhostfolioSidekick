---
name: new-broker-parser
description: >
  Checklist for adding or fixing broker/exchange statement parsers in
  Parsers/ (strategy pattern, real-statement fixtures, colocated xUnit
  tests). Use when asked to "add broker X", implement a parser, or fix a
  failing parse. Triggers on "parser", "broker import", "Parsers".
---

# New Broker Parser

Runbook for adding a broker/exchange importer following the strategy pattern in `Parsers/`.

## Layout
- Production: `Parsers/<Broker>/` — one class per broker implementing `IActivityFileImporter` or `IHistoryDataFileImporter` (both extend `IFileImporter`); shared base `RecordBaseImporter.cs`; multi-format brokers split into per-language/format strategy classes (see `DeGiro/`).
- Tests: colocated per broker at `Parsers.UnitTests/<Broker>/<Broker>ParserTests.cs` (xUnit).
- Fixtures: real statement samples under `Parsers.UnitTests/<Broker>/TestFiles/...`, including an `Invalid/` folder for malformed-input cases. **Never invent statement formats** — fixtures come from the broker's TestFiles.

## Checklist
1. Study one existing simple parser + its tests to copy structure, not content.
2. Implement `<Broker>Parser` in `Parsers/<Broker>/`; reuse shared helpers at the project root (`CurrencyConverter`, `SymbolMapper`, converters); keep parsing defensive (unknown formats → exception, no silent guesses).
3. Registration is automatic: hosts register all importers via `RegisterAllWithInterface<IFileImporter>` and select at runtime with `CanParse(file)` — make `CanParse` precise so a file matches exactly one importer; no manual wiring needed.
4. Tests: at least one happy path and one malformed-input case against real fixtures.

## Gotchas
- The ScalableCapital production directory is misspelled on disk as `Parsers/ScalableCaptial` (missing "i") — use the actual name when navigating; don't "fix" it unless asked.
- Style: tabs (width 4), CRLF, UTF-8. Warnings are errors (`TreatWarningsAsErrors`).

## Validation (required before reporting done)
1. `dotnet build` — 0 warnings.
2. `dotnet test --filter <ParserName>` against Parsers.UnitTests — all pass.
