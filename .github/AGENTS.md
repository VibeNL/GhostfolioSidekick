# GhostfolioSidekick — agent instructions

## Mandatory post-change review

After every code change in this repository, before reporting the work as complete, spawn the `code-reviewer` subagent to review all uncommitted changes; it runs `dotnet build` and the full test suite (`dotnet test`) itself. If its verdict is REQUEST CHANGES, fix the findings and re-run `code-reviewer`; repeat until APPROVE (max 3 rounds — then report remaining findings). Never report a code change as complete without an APPROVE from `code-reviewer`.

**Whole-change review for multi-commit work**: per-slice reviews of uncommitted changes are NOT sufficient when the work spans several commits or sessions. Before a PR is considered done (and before merge), run one final `code-reviewer` pass over the **full branch diff vs `master`** (`git diff origin/master...HEAD`), so bugs committed in earlier slices are caught too. Per-slice-only review has historically missed bugs in previously committed slices that a whole-PR review catches.

## Mandatory test realism

Tests that stub an external boundary (HTTP servers, gRPC, databases) must reproduce the boundary's **actual** response behavior — real status codes, empty bodies, error shapes — not an idealized variant. A stub that returns a JSON `null` body where the real server returns `204 No Content` masks a production bug. Prefer pipeline-level tests (real controller/DI via TestServer, e.g. the `DataApiAuthTests` pattern) for wire contracts; when hand-stubbing, state in the test why the stub matches the real boundary.

## Mandatory self-verification of behavior

Tests and compilation are necessary but not sufficient: before reporting work as complete, the responsible agent must **exercise the changed behavior itself** and be able to point at concrete evidence:

- **Behavior change** → run it: execute the affected UI flow (Playwright UI tests, or a live check against the running app — e.g. ApiService serving the WASM client with a seeded DB, driven by a real browser) and observe the intended outcome (screenshot, rendered element, response payload). For server-side changes, hit the real endpoint(s) and inspect the actual response.
- **Never claim "verified" on the strength of a subagent's word, a successful compile, or a test that only mocks the changed layer.** If the change cannot be exercised locally (e.g. needs an external broker statement or GPU), say so explicitly instead of implying verification.
- Report the evidence (command + observed result, or test name + what it proves) in the completion summary.
