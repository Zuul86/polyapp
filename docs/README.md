# MiniAppHub (`polyapp`) — Agent & Developer Documentation

This `docs/` directory is the authoritative system reference for AI coding agents and developers working on **MiniAppHub** (`polyapp`).

## Documentation Map

| Document | Purpose | When to Read |
| :--- | :--- | :--- |
| [architecture.md](./architecture.md) | End-to-end system architecture, `.NET 10.0` project boundaries, Google Edge OAuth + loopback dev authentication, and client-side WebGL/Three.js design. | Before modifying project dependencies, authentication, routing, or shell layout. |
| [api-and-data-model.md](./api-and-data-model.md) | Azure Functions HTTP endpoints, request/response DTO contracts, cryptographic `ApiAuthGuard`, and Azure Table Storage `UserItems` partition schema. | Before adding or modifying backend endpoints, shared DTOs, or persistence logic. |
| [google-auth-setup.md](./google-auth-setup.md) | Step-by-step Google Cloud Console OAuth client, Netlify Edge env vars, optional Azure Functions proxy, and verification guide. | When deploying or configuring Google authentication and allowlist access. |
| [adding-mini-apps-and-widgets.md](./adding-mini-apps-and-widgets.md) | Step-by-step extensibility guide for adding new dashboard widgets, `/tools/*` mini-apps, and Blazor `IJSObjectReference` ES modules. | When implementing new dashboard widgets or new client-side mini-apps (e.g., 3D Token Generator). |
| [local-dev-and-ci.md](./local-dev-and-ci.md) | Native toolchain overview, Azurite emulator invariants, VS Code `launch.json`/`tasks.json`, gated GitHub Actions CI (`-warnaserror` + Node 22 Edge tests), and Netlify hosting. | When running/debugging locally, modifying `.vscode/` or `.github/workflows/`, or troubleshooting builds. |
| [setup-windows.md](./setup-windows.md) | Step-by-step native Windows 10/11 toolchain setup (`winget`, PowerShell scripts, troubleshooting). | When setting up a Windows development machine. |
| [setup-linux.md](./setup-linux.md) | Step-by-step native Linux (Ubuntu/Debian) toolchain setup (`.NET 10`, `nvm`, `SSL_CERT_DIR`, bash scripts). | When setting up a Linux development machine. |

## Agent Customizations (`.agents/`)

Workspace-scoped rules and skills live in `.agents/` and are automatically discovered by Antigravity:

- **Rules (`.agents/rules/`)**:
  - [AGENTS.md](../.agents/rules/AGENTS.md) — Core invariants for Azurite, VS Code Functions debugging, Linux dev-certs, PR branch synchronization, and `-warnaserror` CI builds.
  - [architecture-and-coding-standards.md](../.agents/rules/architecture-and-coding-standards.md) — `.NET 10.0` project boundaries, Azure Table Storage `System.Text.Json` serialization, and auth invariants.
- **Skills (`.agents/skills/`)**:
  - [pr-and-ci-workflow](../.agents/skills/pr-and-ci-workflow/SKILL.md) — Syncing `origin/main`, validating `-warnaserror` builds, and creating incremental PRs.
  - [local-fullstack-dev](../.agents/skills/local-fullstack-dev/SKILL.md) — Starting Azurite, `Dashboard.Api` (port `7071`), and `Dashboard.Client` (port `5215`).
  - [scaffold-widget-or-miniapp](../.agents/skills/scaffold-widget-or-miniapp/SKILL.md) — End-to-end checklist for adding new widgets and mini-apps.
