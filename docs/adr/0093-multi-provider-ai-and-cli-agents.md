# ADR 0093: Multi-provider AI architecture (HTTP APIs and local CLI agents)

Status: accepted

Amends: ADR 0092 (Dependency injection and interface boundaries), ADR 0083 (Secret encryption and redaction)

## Context
Ghostman's AI features (explaining HTTP responses, generating `gm.test` assertions, generating request/folder/collection documentation, and building requests from natural-language prompts) are currently coupled directly to Google's Gemini Interactions API via `GeminiClient`.

Users want to choose which AI backend powers Ghostman:
1. **Cloud and local HTTP APIs**: Gemini, OpenAI, Anthropic, Ollama, and any OpenAI-compatible endpoint (OpenRouter, Groq, DeepSeek, LM Studio, vLLM, etc.).
2. **Local CLI coding agents**: Claude Code (`claude`), Gemini CLI (`gemini`), Codex (`codex`), or a custom CLI command so users can reuse existing local subscriptions without pasting API keys.

`Ghostman.Core` must remain dependency-free aside from `Jint` (ADR 0035), and all secret material must continue to be redacted before leaving the app (ADR 0083) and encrypted at rest (ADR 0031).

## Decision
1. **Split AI into a task/prompt layer and a transport layer in `Ghostman.Core.Ai`:**
   - `IAiClient` / `AiClient` owns all 7 task methods (`ExplainResponseAsync`, `GenerateTestsAsync`, `GenerateRequestTestsAsync`, `GenerateRequestDocumentationAsync`, `GenerateFolderOverviewAsync`, `GenerateCollectionOverviewAsync`, `BuildRequestFromPromptAsync`), prompt formatting, sensitive header masking, `TokenScanner.Redact(...)`, `StripCodeFences(...)`, and `ParseGeneratedRequest(...)`.
   - `IAiProvider` is a minimal transport interface:
     ```csharp
     public sealed record AiCompletionRequest(
         string SystemInstruction,
         string Prompt,
         JsonObject? ResponseSchema = null,
         string? Model = null);

     public interface IAiProvider
     {
         Task<string> CompleteAsync(AiCompletionRequest request, CancellationToken cancellationToken = default);
     }
     ```
   - What a provider is called, whether it needs a key and which models it offers come from its `AiProviderDescriptor`; `IAiProvider` listed them too until 2026-12-24, but nothing read them there.
   - `IGeminiClient` stays intact as a backward-compatible facade for existing ViewModels and generators until Phase 3 migrates the UI layer directly. **Removed 2026-12-24**, see the amendment below.

2. **Zero-dependency HTTP providers (Phase 1):**
   - `GeminiProvider`: Gemini Interactions API (`/v1/interactions`) with `response_format` JSON schema and model fallback on HTTP `429` / `503`.
   - `OpenAiCompatibleProvider`: `/v1/chat/completions` with configurable base URL (covers OpenAI, Ollama, OpenRouter, Groq, DeepSeek, LM Studio, vLLM).
   - `AnthropicProvider`: Messages API (`/v1/messages`, `x-api-key` and `anthropic-version`).
   - All HTTP providers reuse the shared `HttpClient` owned by `Shell.HttpClientSet` (ADR 0092).

3. **Local CLI agent providers (Phase 2):**
   - `IAiCliRunner` abstracts executable detection on `PATH` and safe `Process` execution using `ProcessStartInfo.ArgumentList` (never shell interpolation), passing the redacted prompt via stdin, capturing stdout, and honoring timeout + `CancellationToken`.
   - Planned adapters: `ClaudeCodeProvider`, `GeminiCliProvider`, `CodexCliProvider`, and `CustomCliProvider`.
   - Claude Code runs with `--safe-mode` (added 2026-12-22): the user's plugins, hooks, skills, MCP servers and CLAUDE.md are not loaded. They took the same prompt from 6-9 s to 70-108 s, close to the 2 minute timeout, and a plugin's notice could end up in the answer. Sign-in still works. A Claude Code version without the flag has to be updated.

4. **Settings and secret storage:**
   - Add `AiSettings` on `RequestSettings` (keeping `GeminiApiKey` / `GeminiModel` for backward compatibility and migrating them into `AiSettings` when present).
   - Encrypt every provider's `ApiKey` at rest via `Secrets.Transform` in `Ghostman.Core.Storage.Secrets`.
   - Support standard environment variable fallbacks: `GEMINI_API_KEY`, `OPENAI_API_KEY`, `ANTHROPIC_API_KEY`.
   - Keep `ActiveProvider` selectable across both API providers and CLI agents via `AiProviderKind`.

5. **Phasing:**
   - Phase 0: This ADR.
   - Phase 1: Core abstractions (`AiSettings`, `IAiProvider`, `IAiClient`, `AiClient`, `GeminiProvider`, `OpenAiCompatibleProvider`, `AnthropicProvider`, `AiProviderFactory`), `Shell.cs` DI registration, and unit tests.
   - Phase 2: `IAiCliRunner` and CLI agent providers (`claude`, `gemini`, `codex`, custom).
   - Phase 3: Settings UI, provider picker, "Test connection", and ViewModel migration.
   - Phase 4: Documentation and `graphify update`.

## Consequences
- No new NuGet packages are added to `Ghostman.Core` or `Ghostman.Presentation`.
- Adding a new API provider or CLI agent only requires implementing `IAiProvider` and registering it in `AiProviderFactory` / `Shell.cs`.
- All existing Gemini callers, tests, and saved `data.json` files continue to work unchanged.
- `Settings.Ai` changed what `data.json` saves, so it is schema version 26 (ADR 0028): an empty migration step (an older file gets Gemini with no providers; `GeminiViewModel` copies `GeminiApiKey` / `GeminiModel` in at start) and corpus file `48-ai-providers.json`. Added after the fact, 2026-12-21.
- Secret redaction and encryption remain centralized in one place.

## Amendment (2026-12-24): `IGeminiClient` removed

- `IGeminiClient` and `GeminiClient` were a second copy of the prompts, redaction, retries and parsing. They are deleted; the view models, `DocumentationGenerator` and `TestSuiteGenerator` take `IAiClient` and `RequestSettings`.
- Behaviour change: folder and collection documentation and the AI test runner use the selected provider. They always called Gemini before, whatever was selected.
- A batch stops before its first request when the selected provider needs an API key and has none (`AiProviderFactory.MissingKeyMessage`). Ollama, custom endpoints and CLI agents need none.
- A view model built without a client uses `AiClient.Default`, one instance for the process, so it does not leak an `HttpClient` (ADR 0092). The app injects its own.
