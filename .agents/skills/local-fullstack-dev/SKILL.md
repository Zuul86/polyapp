---
name: local-fullstack-dev
description: >-
  Use this skill when starting, debugging, or testing the MiniAppHub full-stack
  application locally (Azurite storage emulator, Azure Functions API on port
  7071, Blazor WebAssembly client on port 5215, or .NET HTTPS dev-certs on
  Windows and Linux).
---

# Local Full-Stack Development & Debugging

Use this runbook to start and verify the full-stack environment (`Azurite` + `Dashboard.Api` + `Dashboard.Client`) with the native `.NET 10` toolchain on Windows or Linux. Run all commands from the repository root.

> **First-time setup:** If tools are missing, see [docs/setup-windows.md](../../../docs/setup-windows.md) or [docs/setup-linux.md](../../../docs/setup-linux.md). Ensure `src/Dashboard.Api/local.settings.json` exists (copy it from [local.settings.sample.json](../../../src/Dashboard.Api/local.settings.sample.json)).

## 1. Start or Verify Azurite Storage Emulator

`Dashboard.Api` requires Azurite (`"AzureWebJobsStorage": "UseDevelopmentStorage=true"` in `src/Dashboard.Api/local.settings.json`). The helper scripts probe TCP port `10000`, launch Azurite detached, and keep data outside the repository.

- **Linux (bash):**
  ```bash
  bash scripts/start-azurite.sh
  ```
- **Windows (PowerShell):**
  ```powershell
  powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\start-azurite.ps1
  ```

## 2. Trust .NET HTTPS Development Certificate

- **Linux (bash):** Exports `SSL_CERT_DIR="$HOME/.aspnet/dev-certs/trust:/usr/lib/ssl/certs"` before checking/trusting:
  ```bash
  bash scripts/trust-dev-certs.sh
  ```
- **Windows (PowerShell):**
  ```powershell
  powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\trust-dev-certs.ps1
  ```

## 3. Run the Azure Functions API (`Dashboard.Api`)

Start the isolated worker Functions host on `http://localhost:7071` (same command on Windows and Linux):

```bash
func start --script-root src/Dashboard.Api --port 7071
```

Verify endpoints once running:

- **Linux (bash):**
  ```bash
  curl -sS http://localhost:7071/api/health
  curl -sS http://localhost:7071/api/items/widgets
  curl -sS http://localhost:7071/api/print-status
  ```
- **Windows (PowerShell):**
  ```powershell
  curl.exe -sS http://localhost:7071/api/health
  curl.exe -sS http://localhost:7071/api/items/widgets
  curl.exe -sS http://localhost:7071/api/print-status
  # or: Invoke-RestMethod http://localhost:7071/api/health
  ```

## 4. Run the Blazor WASM Client (`Dashboard.Client`)

Start the Blazor WebAssembly client on `http://localhost:5215` (same command on Windows and Linux):

```bash
dotnet run --project src/Dashboard.Client/Dashboard.Client.csproj --launch-profile http
```

For HTTPS (`https://localhost:7091`), use `--launch-profile https`.

## 5. VS Code F5 Full-Stack Debugging Notes

- Use the **"Full Stack (Client + Functions API)"** compound launch profile in [.vscode/launch.json](../../../.vscode/launch.json).
- Do **not** add `"preLaunchTask": "func: host start"` to `"Attach to .NET Functions"`; `${command:azureFunctions.pickProcess}` automatically resolves and starts the `type: "func"` task in [.vscode/tasks.json](../../../.vscode/tasks.json).
