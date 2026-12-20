---
applyTo: 'AI/**'
---

# AI — Microsoft.Agents.AI stack conventions

The AI stack is **Microsoft.Agents.AI** (.NET Agents SDK via central package management) + `Microsoft.Extensions.AI.Abstractions` — not Semantic Kernel.

## Layout
- `AI.Common/` — abstractions: `ICustomChatClient`, `IAgentToolProvider`, logging, model info.
- `AI.Functions/` — agent tools (`ResearchAgentFunction` + tool provider; online search service).
- `AI.Agents/` — orchestration: `AgentOrchestrator` (session lifecycle, streaming), agent factory + system prompt builder, DI extensions.
- The WASM side lives in `PortfolioViewer.WASM.AI`: WebLLM chat client (JS interop) and `ServerInferenceChatClient` (SSE from the ApiService `/v1/chat/completions` proxy → external OpenAI-compatible server, e.g. Ollama or llama.cpp). Completions name the model per the OpenAI spec, resolved from the localStorage-backed `AiServerModelSelector` or the server's reported models. `ChatClientRouter` resolves Local/Server per call via the localStorage-backed `AiInferenceModeSelector` (user-selectable in the chat UI; no autodetection).

## Rules
- Package versions change in `Directory.Packages.props` only; `Microsoft.Agents.AI*` is a version-locked family — bump together and expect API churn at the SDK boundary.
- New tools = new `IAgentToolProvider` registered in DI, never hardcoded tool lists at call sites.
- Streaming responses are `IAsyncEnumerable<AgentResponseUpdate>`; `FixupMemory()` attaches `tool_call` additional properties for UI display — don't break the message-shape contract the WASM UI renders.
- No API keys or credentials in code, prompts, or test fixtures. WebLLM stays fully client-side; optional server-side inference goes through the ApiService `/v1` proxy (bearer-token protected — see `.github/instructions/portfolioviewer-apiservice.instructions.md`).
- Both inference paths must share the extracted `ToolEnvelope` tool-calling logic (in `PortfolioViewer.WASM.AI`) so function-calling behavior stays identical.

## Validation
- `dotnet build` — 0 warnings (`TreatWarningsAsErrors`).
- Affected AI test projects pass: `AI.Agents.UnitTests`, `AI.Functions.UnitTests`, `PortfolioViewer.WASM.AI.UnitTests`; add `PortfolioViewer.ApiService.UnitTests` when the inference proxy changes.
