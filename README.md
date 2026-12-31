<div align="center">

<img src="docs/images/logo.png" alt="Ghostman logo" width="112">

# Ghostman

**A desktop API client for HTTP, GraphQL and gRPC.**<br>
Works offline without an account. Reads and writes your Postman collections.

[![Latest release](https://img.shields.io/github/v/release/akash-kelkar-amla/Ghostman?color=0d7f6f)](https://github.com/akash-kelkar-amla/Ghostman/releases/latest)
[![CI](https://github.com/akash-kelkar-amla/Ghostman/actions/workflows/ci.yml/badge.svg?branch=main)](https://github.com/akash-kelkar-amla/Ghostman/actions/workflows/ci.yml)
![Windows and Linux](https://img.shields.io/badge/platform-Windows%20%7C%20Linux-0d7f6f)
![.NET 10](https://img.shields.io/badge/.NET-10-512bd4)

[Download](#download) · [Features](#features) · [Build from source](#build-from-source) · [Documentation](#documentation)

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/images/screenshot-dark.png">
  <img src="docs/images/screenshot-light.png" alt="Ghostman showing a saved GET request, its headers, and a formatted JSON response with two passing tests" width="900">
</picture>

</div>

## Download

Get the file for your system from the [latest release](https://github.com/akash-kelkar-amla/Ghostman/releases/latest). There is nothing else to install.

| System | File |
|---|---|
| Windows 10 / 11 | `Ghostman-Setup-<version>-win-x64.exe` or `-win-arm64.exe` |
| Linux (x64) | `ghostman_<version>_amd64.deb` or `Ghostman-<version>-x86_64.AppImage` |

Each release includes `SHA256SUMS.txt` to check your download. Ghostman gets the most hands-on testing on Windows; Linux is covered mainly by automated tests.

**On a Mac?** Mac support is on hold. [v1.3.0](https://github.com/akash-kelkar-amla/Ghostman/releases/tag/v1.3.0) is the last release with Mac downloads, and newer versions are not tested there.

**Coming from Postman?** Choose **Import...** and pick your exported collection (v2.0 or v2.1). Folders, variables, scripts and examples come with it, and anything that can't be imported is listed.

## Features

| Area | What you get |
|---|---|
| **Requests** | HTTP, GraphQL (schema explorer, completion, subscriptions) and gRPC (reflection, streaming). Paste a cURL command to fill in a request, or copy one out as cURL, PowerShell, C# or JavaScript. |
| **Authentication** | Bearer, Basic, API key, OAuth 1.0 and 2.0, Digest, AWS Signature v4, NTLM and Hawk, set per request or inherited from a folder or collection. |
| **Variables** | Environment, collection and global scopes, with completion as you type and secret values encrypted on disk. |
| **Scripts and tests** | JavaScript before and after each request, with a `pm`-compatible API, Chai assertions and `require` for common modules. |
| **Collection runner** | Run a folder or collection with iterations, delays and CSV or JSON data files. |
| **Mock server** | Serve a collection's saved responses from a local port. |
| **AI help (optional)** | Explain responses, write tests and generate docs with Gemini, OpenAI, Claude, Ollama or a local CLI agent. |
| **Teams** | Share collections, assign roles, and settle conflicting edits by keeping yours or taking theirs. |
| **Your way** | Sixteen themes, stacked or side-by-side panes, and tabs that come back with their unsaved edits. |

The [feature guide](docs/features.md) covers all of it in detail, including [what is not supported yet](docs/features.md#not-included).

## Your data

Everything is stored on your machine, in `%APPDATA%\Ghostman` on Windows. Passwords, tokens and secret variables are encrypted with a key that only your user account can read.

Signing in is optional and only needed for teams and sync. Requests in a shared collection are sent as you saved them, so keep secrets in `{{variables}}`. You can also [host the server yourself](docs/self-hosting.md).

## Build from source

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0).

```bash
git clone https://github.com/akash-kelkar-amla/Ghostman.git
cd Ghostman
dotnet run --project src/Ghostman.Desktop
```

Run the tests with `dotnet test`. Close Ghostman first, because a running copy locks the build output.

| Project | What it holds |
|---|---|
| `src/Ghostman.Core` | Requests, variables, scripting, storage and sync, with no UI code |
| `src/Ghostman.Presentation` | View models |
| `src/Ghostman.Desktop` | The Avalonia desktop app |
| `src/Ghostman.Server` | The optional sharing and sync server (ASP.NET Core) |
| `tests/` | xUnit tests for each layer |

To contribute, branch from `dev` and open your pull request against it. New packages and structural changes need a decision record in [`docs/adr`](docs/adr).

## Documentation

- [Feature guide](docs/features.md): every feature in detail
- [Self-hosting](docs/self-hosting.md): run your own sharing and sync server
- [Architecture](docs/architecture.md): how the pieces fit together
- [Decision records](docs/adr): why things are built the way they are
- [Developer handover](handover.md): current state, testing and release steps
- [Roadmap](docs/plans/remaining-requirements.md): what is left to do

Third-party licences are listed in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
