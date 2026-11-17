# ADR 0044: Target .NET 10

Status: accepted

## Context
Every project targeted .NET 8 (`net8.0`, `net8.0-windows`) and `global.json` pinned SDK 8.0.206. .NET 8 support ends in
November 2026; .NET 10 is the current LTS (supported to November 2028) and its SDK and runtimes are already installed on
the development machine.

## Decision
- All projects move to `net10.0` (Core, Presentation, Server, portable tests) and `net10.0-windows` (App, WPF tests).
- `global.json` pins SDK 10.0.400 with `rollForward: latestFeature`; CI reads it through `setup-dotnet`.
- `Microsoft.AspNetCore.Authentication.JwtBearer` (Server, ADR 0020) moves 8.0.10 → 10.0.11 to match the shared framework.
  Other packages (Jint, AvalonEdit, WebView2, xUnit) are unchanged: they target netstandard/net-lower and run on 10.

## Consequences
- Users need the .NET 10 Desktop Runtime; developers need SDK 10.
- No source changes were needed; all three test suites pass unchanged on net10.0.
- Earlier ADRs that say `net8.0` describe the layering, not a version pin; this ADR supersedes the version only.
