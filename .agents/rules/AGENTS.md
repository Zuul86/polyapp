---
trigger: always_on
---

# Workspace Agent Rules (MiniAppHub / polyapp)

## System Documentation & Skills Reference

- Before planning or implementing architectural changes, new widgets, or new mini-apps, read the documentation in [docs/README.md](../../docs/README.md):
  - [docs/architecture.md](../../docs/architecture.md) — System architecture, project boundaries, and authentication model.
  - [docs/api-and-data-model.md](../../docs/api-and-data-model.md) — Azure Functions HTTP endpoints, DTO contracts, and Azure Table Storage `UserItems` partition schema.
  - [docs/adding-mini-apps-and-widgets.md](../../docs/adding-mini-apps-and-widgets.md) — Playbook for adding new dashboard widgets, mini-app routes, and Blazor JS Interop modules.
  - [docs/local-dev-and-ci.md](../../docs/local-dev-and-ci.md) — Native toolchain, Azurite, VS Code tasks/launch configuration, and CI/CD pipelines.
  - [docs/setup-windows.md](../../docs/setup-windows.md) / [docs/setup-linux.md](../../docs/setup-linux.md) — Native OS setup guides.

## Local Development & Debugging Invariants

0. **Native Tooling & Cross-Platform Docs**
   - Tooling is installed natively on Windows and Linux (there is no devcontainer; see `docs/setup-windows.md` and `docs/setup-linux.md`).
   - Commands, skills, and docs must use **repo-relative paths** (never `/workspaces/polyapp`) and provide both bash and PowerShell forms where syntax differs.

1. **Local Storage Emulator (Azurite)**
   - Always use Azurite for local development (`"AzureWebJobsStorage": "UseDevelopmentStorage=true"` in `src/Dashboard.Api/local.settings.json`, copied from `src/Dashboard.Api/local.settings.sample.json`). Do not blank out `AzureWebJobsStorage` to bypass the emulator check.
   - Keep Azurite data outside the repository root so `__azurite_db*__` files never pollute the workspace:
     - **Linux:** `/tmp/azurite` (via `scripts/start-azurite.sh`).
     - **Windows:** `%TEMP%\azurite` (via `scripts/start-azurite.ps1`).
     - `.vscode/settings.json` sets `"azurite.location": "/tmp/azurite"` (outside the repo on both OSes).
   - Start Azurite via `scripts/start-azurite.sh`, `scripts/start-azurite.ps1`, or the `start (azurite)` VS Code task.
   - When checking or starting Azurite in scripts or `.vscode/tasks.json`:
     - Probe TCP port `10000` on `127.0.0.1` (`(echo >/dev/tcp/127.0.0.1/10000) >/dev/null 2>&1` in bash; `System.Net.Sockets.TcpClient` in PowerShell). Never use process-name matching (`pgrep -f azurite`, `Get-Process`).
     - Always launch Azurite detached (`setsid ... </dev/null >/dev/null 2>&1 &` on Linux; `Start-Process -WindowStyle Hidden` on Windows) so closing a terminal PTY does not terminate the daemon.

2. **Azure Functions & Full-Stack VS Code Launch (`.vscode/launch.json` & `.vscode/tasks.json`)**
   - In `.vscode/launch.json`, the `"Attach to .NET Functions"` configuration (`"processId": "${command:azureFunctions.pickProcess}"`) **must not** include `"preLaunchTask": "func: host start"`. In the VS Code Tasks API, the `type: "func"` task has `name: "host start"` (with `source: "func"`), so setting `preLaunchTask: "func: host start"` causes `ms-azuretools.vscode-azurefunctions` to fail with `Failed to find "func: host start" task.`. Omitting `preLaunchTask` lets `azureFunctions.pickProcess` find and start the `func` task automatically.
   - Do not make `build (functions)` depend on `clean (functions)`. Cleaning before every build deletes `Dashboard.Shared.dll` (causing parallel MSBuild lock collisions with `Dashboard.Client`) and forces a slow NuGet re-restore of `WorkerExtensions`.
   - Ensure `src/Dashboard.Api/Dashboard.Api.csproj` preserves `<CopyToOutputDirectory>PreserveNewest</CopyToOutputDirectory>` for `host.json` and `local.settings.json`.

3. **.NET HTTPS Development Certificates on Native Linux (and Windows)**
   - On native Linux (.NET 9/10), `dotnet dev-certs https --trust` requires `SSL_CERT_DIR="$HOME/.aspnet/dev-certs/trust:/usr/lib/ssl/certs"` (or `/etc/pki/tls/certs` on Fedora/RHEL). Keep `SSL_CERT_DIR` in your shell profile and in `scripts/trust-dev-certs.sh` so `dotnet dev-certs https --trust` exits with code `0` instead of code `4` (`PartialTrust`).
   - On Windows, use `scripts/trust-dev-certs.ps1`.

## Pull Request & Gated CI Build Invariants

4. **Incremental PR Workflow & Branch Synchronization**
   - Implement multi-part features as separate, independently verifiable Pull Requests rather than a single monolithic change.
   - Before starting a new PR after the previous PR is merged on GitHub, always fetch the latest `origin/main` (`git fetch origin main`), fast-forward local `main` (`git branch -f main origin/main`), and create the new feature branch directly from `origin/main` (`git checkout -B <branch-name> origin/main`).

5. **Gated GitHub CI Build (`-warnaserror`)**
   - The `main` branch enforces the `build` status check defined in `.github/workflows/ci-build.yml` (`strict: true`, `enforce_admins: true`). Do not bypass branch protection or modify `.github/workflows/ci-build.yml` to weaken compiler checks.
   - Before pushing or opening a PR, always verify that `dotnet build MiniAppHub.slnx --configuration Release -warnaserror` succeeds locally with `0 Warning(s)` and `0 Error(s)`.
