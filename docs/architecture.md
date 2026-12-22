# Ghostman Architectural Diagram

Ghostman is a cross-platform Postman-style HTTP client built on **.NET 10** as a modular monolith with four production projects and three test projects. Every NuGet package in `src/` is governed by an ADR (see [CLAUDE.md](../CLAUDE.md)).

## 1. System & Layer Architecture

```mermaid
flowchart TB
    subgraph Client["Desktop Client (Cross-Platform .NET 10)"]
        direction TB

        subgraph Desktop["src/Ghostman.Desktop (Avalonia 11.3)"]
            Shell["Shell.cs (Composition Root)"]
            Views["Views and Themes (AvaloniaEdit, WebView2 Preview)"]
            KeyStore["OS Key Stores (DPAPI / macOS Keychain / Secret Service)"]
            BrowserHandler["BrowserEngineHandler (WebView2 Bot-Check Fallback)"]
            UiDriver["Automation / UiDriver (Cross-Platform Test Driver)"]
        end

        subgraph Presentation["src/Ghostman.Presentation (MVVM - CommunityToolkit.Mvvm)"]
            MainVM["MainViewModel (Wires Features)"]
            ReqVMs["Request & Response VMs (Tabs, Editor, Response, BulkEdit, Code)"]
            DataVMs["Workspace VMs (Collections, Environments, Variables, History, Cookies)"]
            ScriptVMs["Runner & AI VMs (CollectionRunner, AiTestRunner, Documentation, Gemini)"]
            CollabVMs["Account & Team VMs (Account, Sharing, Teams, Conflicts, Network, Updates)"]
        end

        subgraph Core["src/Ghostman.Core (UI-Free Logic - Jint, gRPC, GraphQL-Parser)"]
            Models["Models (Requests, Collections, Environments, Settings)"]
            Variables["Variables (Env -> Collection -> Globals + Dynamic Vars)"]
            Http["Http (RequestBuilder, AuthSigner, RequestExecutor, BotCheck, CodeGen, Curl)"]
            Scripting["Scripting (ScriptRunner / Jint + Chai, CollectionRunner)"]
            Storage["Storage (IAppDataStore, JsonAppDataStore, Profiles, DataLock, Migrations, Secrets, CookieJarStore)"]
            Sharing["Sharing (OidcSignIn, SyncEngine, CollectionSync, WorkspaceSync, HttpSharingClient, TeamModels)"]
            Security["Security (TokenScanner, WebLinks)"]
            Postman["Postman (v2.0 / v2.1 Import & Export)"]
            Grpc["Grpc (GrpcSchema, DynamicProtoCodec, GrpcCaller)"]
            GraphQL["GraphQL (Schema, Validation, Completion, Query Edits, Subscriptions)"]
            Mock["Mock (MockServer, MockMatcher)"]
            Ai["Ai (GeminiClient, DocumentationComposer/Generator, TestSuiteGenerator)"]
            Updates["Updates (UpdateChecker, AppVersion)"]
        end
    end

    subgraph Server["src/Ghostman.Server (ASP.NET Core .NET 10)"]
        ServerApp["ServerApp / Program.cs (REST API & Middleware)"]
        JwtAuth["JwtBearer Auth (Multi-Issuer OIDC)"]
        Rbac["TeamRbac (Casbin.NET 2.21)"]
        Email["InviteEmailSender (Optional SMTP)"]
        Legal["LegalPages (/legal/terms, /legal/privacy)"]
        IShared["ISharedStore & StoreRules"]
        PgStore["PgSharedStore (Npgsql 10 + SQL Migrations 001-008)"]
        JsonStore["SharedStore (JSON File + StoreBackup)"]
    end

    subgraph External["External Systems & Local OS"]
        LocalDisk["Local Disk (%APPDATA%/Ghostman/ data.json, accounts/, cookies.json)"]
        OsVault["OS Credential Vault (DPAPI / Keychain / secret-tool)"]
        TargetApis["Target HTTP / GraphQL APIs"]
        WebView2["Microsoft Edge WebView2 (Windows)"]
        IdP["OIDC Identity Provider (Auth0 / Entra ID)"]
        Gemini["Google Gemini API"]
        Smtp["SMTP Server"]
        PgDb["PostgreSQL 16+"]
    end

    %% Project dependencies
    Desktop --> Presentation
    Desktop --> Core
    Presentation --> Core
    Server --> Core

    %% Internal wiring
    Shell --> MainVM
    Views --> MainVM
    MainVM --> ReqVMs
    MainVM --> DataVMs
    MainVM --> ScriptVMs
    MainVM --> CollabVMs

    %% Desktop adapters
    KeyStore --> OsVault
    Storage --> KeyStore
    Storage --> LocalDisk
    BrowserHandler --> WebView2
    Http -.->|"Optional fallback"| BrowserHandler

    %% External calls from Core
    Http -->|"HTTPS / Proxy / Client Certs"| TargetApis
    Sharing -->|"PKCE OAuth2 Flow"| IdP
    Sharing -->|"HTTPS + Bearer JWT"| ServerApp
    Ai -->|"Redacted Prompts"| Gemini

    %% Server internals & external calls
    ServerApp --> JwtAuth
    ServerApp --> Rbac
    ServerApp --> Legal
    ServerApp --> Email
    ServerApp --> IShared
    JwtAuth -.->|"Token Validation"| IdP
    Email --> Smtp
    IShared --> PgStore
    IShared --> JsonStore
    PgStore --> PgDb
```

## 2. Request Execution & Scripting Pipeline

```mermaid
sequenceDiagram
    participant UI as RequestEditorView / ViewModel
    participant Sc as ScriptRunner (Jint + Chai)
    participant Var as Variables & AuthSigner
    participant Exec as RequestExecutor
    participant API as Target HTTP API
    participant Edge as BrowserEngineHandler (WebView2)
    participant Resp as ResponseViewModel

    UI->>Sc: Run Pre-request scripts (Collection -> Folder -> Request)
    Sc-->>Var: Update env / collection / global variables
    UI->>Var: Resolve {{variables}}, inherit auth, build HTTP message
    Var->>Exec: Prepared HttpRequestMessage + NetworkOptions + CookieJar
    Exec->>API: Send HTTP request (supports Cancel)
    API-->>Exec: HTTP response

    alt Cloudflare / Bot Challenge detected
        Exec->>Edge: Retry via WebView2 (remember host in Settings)
        Edge->>API: Browser-backed request
        API-->>Edge: Response (tagged "via Edge")
        Edge-->>Exec: ResponseResult
    end

    Exec-->>Sc: Run Post-response scripts & gm.test() / gm.expect()
    Sc-->>Resp: Test results, console logs, variable updates
    Exec-->>Resp: Status, timing, size, headers, body, cookies
    Resp-->>UI: Render Pretty / Raw / Tree / Preview + Test Results
```

## 3. Sharing, Accounts & Sync Architecture

```mermaid
flowchart LR
    subgraph DesktopSync["Desktop Client"]
        AccVM["AccountViewModel & SharingViewModel"]
        TeamsVM["TeamsViewModel"]
        Oidc["OidcSignIn (Loopback PKCE :17823/:27823/:37823)"]
        Engine["SyncEngine (5s interval + on Save)"]
        ColSync["CollectionSync (Shared Collections & Folders)"]
        WsSync["WorkspaceSync (Personal Workspace, Secrets Stripped)"]
        Client["HttpSharingClient (ISharingClient)"]
        Profiles["Profiles (Local vs accounts/<key>/)"]
    end

    subgraph SharingServer["Ghostman.Server"]
        Endpoints["ServerApp Endpoints"]
        Auth["Multi-Issuer JwtBearer"]
        Casbin["TeamRbac (Casbin.NET)"]
        Store["ISharedStore (PgSharedStore / SharedStore)"]
        Rules["StoreRules (Size Caps & Conflict Checks)"]
        Mailer["InviteEmailSender"]
    end

    AccVM --> Oidc
    AccVM --> Profiles
    AccVM --> Engine
    TeamsVM --> Client
    Engine --> ColSync
    Engine --> WsSync
    ColSync --> Client
    WsSync --> Client
    Client -->|"JWT Bearer"| Endpoints
    Endpoints --> Auth
    Endpoints --> Casbin
    Endpoints --> Rules
    Endpoints --> Mailer
    Rules --> Store
```

## 4. Solution Projects & Test Coverage

| Project | Target | Key Dependencies | Responsibility |
| :--- | :--- | :--- | :--- |
| [Ghostman.Core](../src/Ghostman.Core/Ghostman.Core.csproj) | `net10.0` | `Jint 4.17.0` (embedded `chai.js`), `Google.Protobuf`, `Grpc.Net.Client`, `Grpc.Reflection` (ADR 0080), `GraphQL-Parser` (ADR 0094) | UI-free domain models, variable resolution, HTTP execution/auth, Jint scripting, storage/encryption, OIDC & sync engines, Postman import/export, gRPC and GraphQL clients, mock server, Gemini AI, update checks. |
| [Ghostman.Presentation](../src/Ghostman.Presentation/Ghostman.Presentation.csproj) | `net10.0` | `CommunityToolkit.Mvvm 8.4.0` | Feature-scoped ViewModels wired in `MainViewModel`; OS dialogs, pickers, and clipboard accessed via delegates. |
| [Ghostman.Desktop](../src/Ghostman.Desktop/Ghostman.Desktop.csproj) | `net10.0` | `Avalonia 11.3.23`, `AvaloniaEdit 11.4.1`, `ProtectedData`, `WebView2` | Cross-platform desktop shell (`Shell.cs`), views/themes, OS key stores (DPAPI, Keychain, Secret Service), WebView2 preview & bot-check fallback, `UiDriver`. |
| [Ghostman.Server](../src/Ghostman.Server/Ghostman.Server.csproj) | `net10.0` | `JwtBearer 10.0.11`, `Casbin.NET 2.21.4`, `Npgsql 10.0.3`, `Microsoft.Bcl.Cryptography` (pinned) | Optional ASP.NET Core sharing/sync server supporting PostgreSQL (`Migrations/001`–`008`) or JSON file store, Casbin RBAC teams, SMTP invites, and embedded legal pages. |
| `Ghostman.Core.Tests` | `net10.0` | xUnit | Unit and integration tests for Core and Server (Windows, macOS, Linux). |
| `Ghostman.Presentation.Tests` | `net10.0` | xUnit | ViewModel behavior tests (Windows, macOS, Linux). |
| `Ghostman.Desktop.Tests` | `net10.0` | xUnit + Avalonia headless | Window, control, and UI tests (Windows, macOS, Linux). |

> [!NOTE]
> **Security Boundaries:** Passwords, tokens, API keys, cookies, and secret variable values are encrypted at rest with a per-OS-user key (`DPAPI`, macOS Keychain, or Linux Secret Service). Secret variable values never leave the device during personal sync or Postman export, and sensitive headers/tokens are redacted before sending prompts to Gemini AI.
