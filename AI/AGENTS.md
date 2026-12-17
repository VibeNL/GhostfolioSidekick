# AI — Microsoft.Agents.AI stack conventions

The AI stack is **Microsoft.Agents.AI** (.NET Agents SDK via central package management) + `Microsoft.Extensions.AI.Abstractions` — not Semantic Kernel.

## Layout
- `AI.Common/` — abstractions: `ICustomChatClient`, `IAgentToolProvider`, logging, model info.
- `AI.Functions/` — agent tools (`ResearchAgentFunction` + tool provider; online search service).
- `AI.Agents/` — orchestration: `AgentOrchestrator` (session lifecycle, streaming), agent factory + system prompt builder, DI extensions.
- The WASM side lives in `PortfolioViewer.WASM.AI` (WebLLM chat client via JS interop) — see that project's conventions.

## Rules
- Package versions change in `Directory.Packages.props` only; `Microsoft.Agents.AI*` is a version-locked family — bump together and expect API churn at the SDK boundary.
- New tools = new `IAgentToolProvider` registered in DI, never hardcoded tool lists at call sites.
- Streaming responses are `IAsyncEnumerable<AgentResponseUpdate>`; `FixupMemory()` attaches `tool_call` additional properties for UI display — don't break the message-shape contract the WASM UI renders.
- No API keys or credentials in code, prompts, or test fixtures; WebLLM runs fully client-side — keep it that way.

## Validation
- `dotnet build` — 0 warnings (`TreatWarningsAsErrors`).
- Affected AI test projects pass: `AI.Agents.UnitTests`, `AI.Functions.UnitTests`, `PortfolioViewer.WASM.AI.UnitTests`.
