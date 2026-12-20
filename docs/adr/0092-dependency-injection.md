# ADR 0092: Dependency injection with `Microsoft.Extensions.DependencyInjection` and interface boundaries

Status: accepted

Amends: ADR 0059 (Avalonia shell composition root), ADR 0032 (Presentation layer)

## Context
An audit of the solution showed that Ghostman already depended on interfaces at several I/O boundaries (`IAppDataStore`,
`ISharingClient`, `ISignIn`, `IDeviceKeyStore`, `IUpdateChecker`, `IInviteEmailSender`, `ISharedStore`), but several
hard dependencies and wiring inconsistencies remained:

1. `Ghostman.Desktop` used manual wiring in `Shell.cs` with no formal service container.
2. `Ghostman.Server` registered `IInviteEmailSender` and `SyncState` in ASP.NET Core's `IServiceCollection`, while
   capturing `ISharedStore` in route handler closures instead of resolving it through DI.
3. Four ViewModels (`MainViewModel`, `GeminiViewModel`, `DocumentationViewModel`, `AiTestRunnerViewModel`) fell back to
   `client ?? new GeminiClient()`, leaking undisposed `HttpClient`/`SocketsHttpHandler` instances and coupling ViewModels
   to the concrete `GeminiClient`.
4. `AuthEditor` (a Desktop View) called `OAuth2TokenClient.RequestTokenAsync(currentAuth, null)` directly, creating a
   fresh `HttpClient` per click and bypassing the ViewModel/service layer.
5. `UpdatesViewModel` fell back to `new UpdateChecker()`, which relied on a static `SharedHttp` and read
   `GHOSTMAN_UPDATE_URL` directly.
6. `MockServerViewModel` instantiated `new MockServer(collection)` directly inside its constructor.
7. `AccountViewModel`, `CollectionsViewModel`, `EnvironmentsViewModel`, and `MainViewModel` called `System.IO.File`
   directly for import/export flows.

## Decision
1. **Add `Microsoft.Extensions.DependencyInjection` only at the Desktop composition root (`src/Ghostman.Desktop`).**
   - `Ghostman.Core` and `Ghostman.Presentation` remain free of DI-container packages so domain logic and ViewModels stay
     loosely coupled and depend solely on interfaces and constructor injection.
   - `Ghostman.Server` already ships `Microsoft.Extensions.DependencyInjection` through `Microsoft.NET.Sdk.Web`.
   - `Shell.cs` builds a `ServiceCollection` / `ServiceProvider` registering singletons and factories for `IAppDataStore`,
     `RequestExecutor`, `ISignIn`, `ISharingClient`, `IGeminiClient`, `IUpdateChecker`, `IOAuth2TokenClient`,
     `IFileSystem`, `CookieJarStore`, `Func<Collection, IMockServer>`, `PreviewFiles`, `AccountViewModel` (when
     profiles are enabled), and `MainViewModel`. `Shell.Dispose()` disposes the `ServiceProvider` so every owned
     disposable service (`HttpClient`, `RequestExecutor`, `GeminiClient`, `PreviewFiles`, etc.) is cleaned up reliably,
     followed by releasing `DataLock`.

2. **Extract minimal interfaces at remaining I/O boundaries in `Ghostman.Core`:**
   - `IGeminiClient` (implemented by `GeminiClient`)
   - `IOAuth2TokenClient` (implemented by `OAuth2TokenClientService`, reusing an injected `HttpClient`)
   - `IMockServer` (implemented by `MockServer`)
   - `IFileSystem` (implemented by `PhysicalFileSystem` for reading/writing import, export, and markdown files)

3. **Keep ViewModels loosely coupled:**
   - `MainViewModel` continues to accept optional defaults where convenient for existing callers/tests, while preferring
     interfaces (`IGeminiClient`, `IUpdateChecker`, `IOAuth2TokenClient`, `IFileSystem`, `Func<Collection, IMockServer>`)
     and never instantiating undisposed `HttpClient`-owning services inside child ViewModels when a shared instance is
     provided by the composition root.
   - `AuthEditor` delegates OAuth2 token requests through an injected `Func<AuthDef, Task<OAuth2TokenResult>>` /
     `IOAuth2TokenClient` instead of calling `OAuth2TokenClient.RequestTokenAsync(..., null)` directly.

4. **Register `ISharedStore` and `IReadOnlyList<IssuerSettings>` in `Ghostman.Server` DI:**
   - `ServerApp.Build` registers `ISharedStore` and `IReadOnlyList<IssuerSettings>` as singletons in `builder.Services`
     (matching `IInviteEmailSender` and `SyncState`) and resolves `ISharedStore` via Minimal API parameter injection.

5. **Preserve 100% of existing behavior:**
   - All existing public constructors remain compatible (or provide clean overloads / defaults) so existing tests and
     callers keep working without behavioral change.
   - No runtime workflow, storage format, sync protocol, or UI behavior changes.

## Consequences
- Every I/O dependency in `Ghostman.Desktop` and `Ghostman.Server` is registered and disposed in one place.
- `Ghostman.Core` and `Ghostman.Presentation` remain pure `net10.0` libraries with no DI-container coupling.
- Unit tests can substitute fakes for Gemini, OAuth2 token exchange, mock servers, and file I/O cleanly.
- `Shell.Dispose()` owns deterministic teardown of the `ServiceProvider` and all `IDisposable` singletons.
