---
applyTo: 'PortfolioViewer/PortfolioViewer.ApiService/**'
---

# PortfolioViewer.ApiService — backend conventions

ASP.NET Core backend serving the Blazor WASM client (static files + SPA fallback), REST controllers, a gRPC-Web sync service, and the optional server-side LLM inference proxy. Also embedded in ContainerHost (single-process image).

## Pipeline order (do not reorder)

`UseCors` → `UseExceptionHandler` → `UseRouting` → `UseGrpcWeb` → controllers/gRPC → AI server middleware → `UseStaticFiles` → `MapFallbackToFile("index.html")` **last**. Moving the fallback earlier makes API routes return HTML with 200.

## Server-side AI inference (`AiServer/`)

- Delegates to an external OpenAI-compatible server (Ollama, llama.cpp's `llama-server`, ...), configured via `AiServer:BaseUrl`; proxies `/v1/*` (chat completions + model management) behind the app's bearer token (`AiServerAuth`, fixed-time comparison against `GhostfolioAccessToken`).
- Not configured → explicit 503 JSON on `/v1`; never let the SPA fallback answer it.
- The AI proxy HttpClient (`AiServerProxy.ClientName`) has `Timeout.InfiniteTimeSpan` and deliberately **no** resilience handler — streaming completions run for minutes and Polly retries only delay failure detection. Don't add `.AddStandardResilienceHandler()` to that client; the unnamed default client used by `ProxyController` deliberately has one.
- Keep the protected surface defined in one place: `AiServerAuth.Protects` is reused by both the auth guard and the 503 fallback.

## gRPC

- `SyncGrpcService` (gRPC-Web enabled) syncs the viewer's SQLite tables; protos live in `Protos/` — regenerate with the gRPC tooling, never hand-edit.

## Other conventions

- SQLite `DatabaseContext` is registered through `IConfigurationHelper.GetConnectionStringBackup()` (both `AddDbContext` and the factory).
- CORS is closed by default; set `Cors:AllowedOrigins` only for split-domain deployments (UI on a different origin than the API).
- `ProxyController` is a generic upstream proxy with a scheme allowlist — keep the allowlist strict.
- OpenAPI + Scalar are mapped in Development only.

## Validation before reporting done

1. `dotnet build` — 0 warnings.
2. `PortfolioViewer.ApiService.UnitTests` pass; also `IntegrationTests` when DB/sync behavior changes.