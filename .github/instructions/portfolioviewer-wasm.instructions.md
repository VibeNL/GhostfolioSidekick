---
applyTo: 'PortfolioViewer/PortfolioViewer.WASM/**'
---

# PortfolioViewer.WASM — Blazor WASM client conventions

## CSS placement (pick by scope; never define one selector in two places)
1. `wwwroot/css/app.css` — permanent global rules: app-wide table typography, mobile media queries (≤768px), shared utilities.
2. `<Component>.razor.css` — build-time scoped to that component (attribute selector → higher specificity than app.css); use `::deep` for descendants.
3. Inline `<style>` blocks in `.razor` markup — **global at runtime** while the page is mounted, removed on navigation. Legacy pattern: do not add new ones; bare/common selectors there leak app-wide during mount (cross-mechanism duplication caused the mobile table-nowrap bug).

Before moving a rule to `app.css`, grep the target class across all `.razor` markup **and** `.razor.css` files — if non-owner pages use it, the move restyles those pages and needs per-page Playwright screenshot verification first. Treat CSS consolidation as a dedicated task with before/after screenshots, not an opportunistic cleanup.

## Blazor/WASM gotchas
- BL0012: don't call `StateHasChanged()` at the end of async event handlers — re-render is automatic; with `TreatWarningsAsErrors` it's a build error.
- HttpClient handlers: register `DelegatingHandler`s with `.AddHttpMessageHandler(...)`, never `.ConfigurePrimaryHttpMessageHandler(...)` (the primary handler has a null `InnerHandler` → every request throws before network I/O).
- Exception text can surface as raw SR resource keys (e.g. `net_http_handler_not_assigned`) — decode via dotnet/runtime `Strings.resx`.

## UI tests
Playwright suite in `PortfolioViewer.WASM.UITests` — follow the **uitest** skill (runbook, page objects, triage). Mobile viewport regressions: set a phone-class viewport before `SetupAsync()`, then assert no horizontal overflow.
