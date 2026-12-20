---
applyTo: 'Parsers/**'
---

# Parsers — broker/exchange importers

Strategy pattern: one class per broker implementing `IActivityFileImporter` or `IHistoryDataFileImporter` (both extend `IFileImporter`), sharing the base in `RecordBaseImporter.cs`. Importers are auto-registered by hosts (`RegisterAllWithInterface<IFileImporter>` in `GhostfolioSidekick/Program.cs`) and self-select at runtime via `CanParse(file)` — no manual wiring, but keep `CanParse` precise so a file matches exactly one importer.

## Layout
- Production: `Parsers/<Broker>/` (Bitvavo, Bunq, CentraalBeheer, Coinbase, DeGiro, Generic, Nexo, NIBC, ScalableCaptial, TradeRepublic, Trading212, Trine). Multi-format brokers split into per-language/format strategy classes (see `DeGiro/`).
- Tests: colocated per broker at `Parsers.UnitTests/<Broker>/<Broker>ParserTests.cs` (xUnit).
- Fixtures: real statement samples under `Parsers.UnitTests/<Broker>/TestFiles/...`, including an `Invalid/` folder for malformed-input cases. **Never invent statement formats** — fixtures come from the broker's TestFiles.

## Rules
- New parser = new class + colocated tests covering at least one happy path and one malformed-input case.
- Reuse shared helpers in this project root (`CurrencyConverter`, `SymbolMapper`, converters) instead of forking per broker.
- Style: tabs (width 4), CRLF, UTF-8; warnings are errors (`TreatWarningsAsErrors`).

## Gotcha
The ScalableCapital production directory is misspelled on disk as `Parsers/ScalableCaptial` (missing "i") — use the actual name when navigating; don't "fix" it unless asked.

## Validation before reporting done
1. `dotnet build` — 0 warnings.
2. `dotnet test --filter <ParserName>` against Parsers.UnitTests — all pass.
