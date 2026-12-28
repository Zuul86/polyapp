# Windows Native Development Setup

Set up the MiniAppHub (`polyapp`) toolchain natively on Windows 10/11 (PowerShell).

## 1. Prerequisites

- Windows 10 or 11
- [`winget`](https://learn.microsoft.com/windows/package-manager/winget/) (pre-installed on modern Windows via App Installer)

## 2. Install Tooling

Run in PowerShell:

```powershell
# Required
winget install Microsoft.DotNet.SDK.10
winget install OpenJS.NodeJS.LTS
winget install Git.Git

# Optional (needed for Azure/GitHub CLI workflows)
winget install Microsoft.AzureCLI
winget install GitHub.cli
```

Open a **new** PowerShell window so `PATH` refreshes, then install Azure Functions Core Tools v4 and Azurite globally via npm:

```powershell
npm install -g azure-functions-core-tools@4 azurite
```

> **Alternative for Functions Core Tools:** `winget install Microsoft.Azure.FunctionsCoreTools`

Open a new terminal again if `func` or `azurite` is not immediately recognized.

## 3. Trust the .NET HTTPS Development Certificate

```powershell
.\scripts\trust-dev-certs.ps1
```

Approve the Windows certificate trust prompt if one appears.

## 4. Create Local Functions Settings

Copy the committed sample file to `src\Dashboard.Api\local.settings.json` (which is gitignored):

```powershell
Copy-Item src\Dashboard.Api\local.settings.sample.json src\Dashboard.Api\local.settings.json
```

Fill in optional keys (`TableStorageConnectionString`, `TableStorageTableName`, `DashboardApiKey`, `BambuWebhookSecret`, `GoogleAuth__ClientId`, `GoogleAuth__AllowedEmails`, `GoogleAuth__EdgeProxySecret`, `GoogleAuth__RequireAuth`, `APPLICATIONINSIGHTS_CONNECTION_STRING`) only if you need them; leave `TableStorageConnectionString` blank for pre-seeded in-memory data, or set it to `UseDevelopmentStorage=true` to persist to Azurite Table Storage on port `10002`.

## 5. Verify Installation & Build

```powershell
.\scripts\check-tools.ps1
dotnet build MiniAppHub.slnx --configuration Release -warnaserror
```

## 6. Run Locally

### Option A: VS Code F5
Install the recommended extensions from [.vscode/extensions.json](../.vscode/extensions.json), then run the **"Full Stack (Client + Functions API)"** compound configuration in Run and Debug.

> **Note on `azurite.location`:** [.vscode/settings.json](../.vscode/settings.json) sets `"azurite.location": "/tmp/azurite"`. On Windows, the VS Code Azurite extension resolves that path to `<drive>:\tmp\azurite` (outside the repository), while `scripts\start-azurite.ps1` uses `%TEMP%\azurite`.

### Option B: CLI (Three Terminals or Detached Azurite)

From the repository root:

```powershell
# 1. Start Azurite (detached, stores data in %TEMP%\azurite)
.\scripts\start-azurite.ps1

# 2. Start Azure Functions API (http://localhost:7071)
func start --script-root src/Dashboard.Api --port 7071

# 3. In another terminal, start Blazor WASM Client (http://localhost:5215)
dotnet run --project src/Dashboard.Client/Dashboard.Client.csproj --launch-profile http
```

For HTTPS (`https://localhost:7091`), use `--launch-profile https`.

## 7. Script Execution Policy

If PowerShell blocks `.ps1` scripts on your machine, invoke them with:

```powershell
powershell -ExecutionPolicy Bypass -File .\scripts\check-tools.ps1
```

(The VS Code tasks in [.vscode/tasks.json](../.vscode/tasks.json) already pass `-ExecutionPolicy Bypass`.)

## 8. Troubleshooting

- **`func` or `azurite` not found after `npm install -g`:** Ensure `%APPDATA%\npm` is on your User `PATH`, then open a new terminal.
- **Port `10000` already in use:** Azurite may already be running (either from an earlier detached launch or the VS Code Azurite extension). Probe it with:
  ```powershell
  $c = New-Object System.Net.Sockets.TcpClient
  try { $c.Connect('127.0.0.1', 10000); "Port 10000 is open" } finally { $c.Dispose() }
  ```
  To inspect which process owns port `10000`, run `netstat -ano | findstr :10000`.
- **`local.settings.json` missing after clone:** Re-run `Copy-Item src\Dashboard.Api\local.settings.sample.json src\Dashboard.Api\local.settings.json`.
