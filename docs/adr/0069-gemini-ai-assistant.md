# ADR 0069: Gemini AI Assistant

Status: accepted (2026-11-30)

## Context

Users debugging API responses, writing `gm.test(...)` post-response assertions, or drafting new HTTP requests from API documentation can benefit from an integrated AI assistant inside Ghostman. Per `CLAUDE.md`, packages in `src` are strictly controlled by ADR, so adding a third-party AI SDK NuGet package to `Ghostman.Core` would require justifying a new dependency, whereas `Ghostman.Core` already has `HttpClient` and `System.Text.Json`.

We also need to ensure:
1. API keys are never stored in plaintext on disk (consistent with ADR 0031).
2. Sensitive request/response headers (`Authorization`, `Cookie`, `X-Api-Key`, `X-Goog-Api-Key`, etc.) are not leaked to external AI endpoints.
3. All AI logic remains UI-free in `Ghostman.Core` and `Ghostman.Presentation`, reusable by both WPF (`Ghostman.App`) and Avalonia (`Ghostman.Desktop`).

## Decision

1. **Zero-dependency REST client (`Ghostman.Core.Ai.GeminiClient`)**:
   - Calls the Gemini Interactions API (`POST https://generativelanguage.googleapis.com/v1/interactions`) directly using `HttpClient` and `System.Text.Json` with `x-goog-api-key`, `store: false`, and `gemini-4-hydrogen` as the default model (`SupportedModels`: `gemini-4-hydrogen`, `gemini-4-argon`, `gemini-4-neon`, `gemini-4-carbon`, `gemini-3.5-flash-lite`).
   - Provides three capabilities:
     - `ExplainResponseAsync`: summarizes status, headers, and body (truncated to 24,000 chars) and diagnoses 4xx/5xx or transport errors.
     - `GenerateTestsAsync`: generates Ghostman JavaScript post-response tests (`gm.test(...)` / `gm.expect(...)`).
     - `BuildRequestFromPromptAsync`: uses `response_format` JSON schema structured output to produce a `GeneratedRequest` (name, method, URL, headers, body, `RawLanguage`).

2. **Settings & encrypted secret storage (`RequestSettings`, `Secrets`)**:
   - `RequestSettings` adds `GeminiApiKey` (default `""`) and `GeminiModel` (default `gemini-4-hydrogen`).
   - `Secrets.Transform` encrypts/decrypts `Settings.GeminiApiKey` at rest using `SecretCipher` (ADR 0031).
   - `GeminiClient.ResolveApiKey` reads `Settings.GeminiApiKey` first and falls back to the `GEMINI_API_KEY` environment variable when empty.

3. **Presentation & UI (`GeminiViewModel`, `MainWindow.xaml`, `SettingsView`)**:
   - `GeminiViewModel` in `Ghostman.Presentation` coordinates prompt input, busy/error state, result output, inserting generated tests into `PostResponseScript`, and applying `GeneratedRequest` to the active `RequestEditorViewModel`.
   - `Ghostman.App` exposes a **Gemini** tab in the Response `TabControl` and a dedicated **Gemini AI** category tab in `SettingsView.xaml` (mirrored in `Ghostman.Desktop/Views/SettingsView.axaml`).

## Invariants
1. **No new NuGet packages**: `Ghostman.Core` uses only `HttpClient` and `System.Text.Json`.
2. **Secret protection**: `Settings.GeminiApiKey` is encrypted at rest by `Secrets.Transform`; sensitive request/response headers are redacted as `[redacted]` before sending context to Gemini.
3. **Stateless by default**: Interactions are sent with `"store": false`.
