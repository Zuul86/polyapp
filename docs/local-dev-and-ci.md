# Local Development, VS Code Debugging & CI/CD

## 1. Native Toolchain

MiniAppHub uses a **natively installed** `.NET 10.0` toolchain on both Windows and Linux (the legacy Dev Container has been removed). Follow the setup guide for your OS:

- **Windows:** [setup-windows.md](./setup-windows.md)
- **Linux:** [setup-linux.md](./setup-linux.md)

### Required Tools
- **.NET 10.0 SDK** (`dotnet`)
- **Node.js LTS** (`node`, `npm`)
- **Azure Functions Core Tools v4** (`func`)
- **Azurite** (`azurite`)
- **Git** (`git`)

### Optional Tools
- **Azure CLI** (`az` + Bicep)
- **GitHub CLI** (`gh`)

Verify your environment with `scripts/check-tools.sh` (Linux/macOS) or `scripts\check-tools.ps1` (Windows).

### Local Ports
- `5215`: `Dashboard.Client` (Blazor WebAssembly HTTP profile)
- `7091`: `Dashboard.Client` (Blazor WebAssembly HTTPS profile)
- `7071`: `Dashboard.Api` (Azure Functions v4 HTTP host)
- `10000–10002`: Azurite Blob, Queue, and Table emulators

### .NET HTTPS Dev-Certs
- **Linux:** `.NET 9/10` writes user certificates to `$HOME/.aspnet/dev-certs/trust` and requires OpenSSL's `SSL_CERT_DIR` environment variable to include both that directory and `/usr/lib/ssl/certs` (or `/etc/pki/tls/certs` on Fedora/RHEL):
  ```bash
  export SSL_CERT_DIR="$HOME/.aspnet/dev-certs/trust:/usr/lib/ssl/certs"
  ```
  Keep this export in your shell profile (`~/.bashrc` / `~/.zshrc`). Run `bash scripts/trust-dev-certs.sh` to check and trust the certificate with exit code `0`.
- **Windows:** Run `.\scripts\trust-dev-certs.ps1` (which wraps `dotnet dev-certs https --check --trust` / `--trust`).

---

## 2. Azurite Storage Emulator Invariants

Copy [src/Dashboard.Api/local.settings.sample.json](../src/Dashboard.Api/local.settings.sample.json) to `src/Dashboard.Api/local.settings.json`, which configures `"AzureWebJobsStorage": "UseDevelopmentStorage=true"`.

- **Storage Location:** Always keep Azurite state outside the git repository root so `__azurite_db*__` files are never created in the workspace:
  - **Linux:** `/tmp/azurite` (via [scripts/start-azurite.sh](../scripts/start-azurite.sh))
  - **Windows:** `%TEMP%\azurite` (via [scripts/start-azurite.ps1](../scripts/start-azurite.ps1))
  - [.vscode/settings.json](../.vscode/settings.json) sets `"azurite.location": "/tmp/azurite"` (which the VS Code extension resolves to `<drive>:\tmp\azurite` on Windows, also outside the repo).
- **Health Probe:** Check whether Azurite is running by probing TCP port `10000`:
  - **Linux (bash):** `(echo >/dev/tcp/127.0.0.1/10000) >/dev/null 2>&1`
  - **Windows (PowerShell):** `System.Net.Sockets.TcpClient` connecting to `127.0.0.1:10000` (fast; avoids `Test-NetConnection` overhead).
  - Never use process-name matching (`pgrep -f azurite`, `Get-Process`), which can false-match subshells or extension installers.
- **Detached Session:** Launch Azurite detached so closing a task terminal does not terminate the daemon:
  - **Linux:** `setsid azurite ... </dev/null >/dev/null 2>&1 &`
  - **Windows:** `Start-Process -WindowStyle Hidden -FilePath azurite.cmd ...`

---

## 3. VS Code Debugging (`.vscode/launch.json` & `.vscode/tasks.json`)

### Launch Profiles ([.vscode/launch.json](../.vscode/launch.json))
1. **`Launch Dashboard.Client (HTTP)` / `(HTTPS)`**: Builds `Dashboard.Client` (`preLaunchTask: "build (client)"`) and runs `dotnet run --no-build`.
2. **`Attach to .NET Functions`**: Uses `"processId": "${command:azureFunctions.pickProcess}"`.
   - **Important Invariant:** Do **not** add `"preLaunchTask": "func: host start"` to `"Attach to .NET Functions"`. The VS Code Azure Functions extension (`ms-azuretools.vscode-azurefunctions`) registers the `type: "func"` task with `name: "host start"` and `source: "func"`, and `azureFunctions.pickProcess` automatically finds and starts it.
3. **`Full Stack (Client + Functions API)`**: Compound launch configuration that runs `preLaunchTask: "build (functions)"` (which depends on `start (azurite)`) and launches both the Functions debugger and the Blazor WASM client.

### Build Task Graph ([.vscode/tasks.json](../.vscode/tasks.json))
- `start (azurite)` and `trust (dev-certs)` use `type: "process"` with per-OS overrides:
  - `linux` / `osx`: `bash ${workspaceFolder}/scripts/<name>.sh`
  - `windows`: `powershell.exe -NoProfile -ExecutionPolicy Bypass -File ${workspaceFolder}\scripts\<name>.ps1`
- `build (functions)` depends on `start (azurite)` (and **never** on `clean (functions)`, avoiding parallel MSBuild lock collisions on `Dashboard.Shared.dll` and unnecessary `WorkerExtensions` NuGet restores).
- `build (client)` depends on `trust (dev-certs)`.

---

## 4. Gated GitHub Actions CI & Branch Protection

Defined in [.github/workflows/ci-build.yml](../.github/workflows/ci-build.yml):
- Triggers on every `pull_request` targeting `main` and every `push` to `main`.
- Runs on `ubuntu-latest` with `.NET 10.0.x` and `Node.js 22`:
  1. `dotnet restore MiniAppHub.slnx`
  2. `dotnet build MiniAppHub.slnx --configuration Release --no-restore -warnaserror`
  3. `dotnet test MiniAppHub.slnx --configuration Release --no-build --verbosity normal`
  4. `dotnet publish src/Dashboard.Client/Dashboard.Client.csproj --configuration Release --no-build --output release`
  5. `node --test tests/edge/google-auth-core.test.ts`
- **Branch Protection:** `main` requires the `build` check to pass (`strict: true`, `enforce_admins: true`) before any PR can be merged.

---

## 5. Static Frontend Hosting & Automated Deploy (Netlify)

Configured in [netlify.toml](../netlify.toml), [netlify/edge-functions/google-auth.ts](../netlify/edge-functions/google-auth.ts), and [.github/workflows/deploy-netlify.yml](../.github/workflows/deploy-netlify.yml):
- Pins `DOTNET_VERSION = "10.0"`.
- Publishes `src/Dashboard.Client/Dashboard.Client.csproj -c Release -o release` and serves `release/wwwroot`.
- Applies companion security headers (`X-Content-Type-Options`, `X-Frame-Options`, `Content-Security-Policy: frame-ancestors 'none'`, `Referrer-Policy`, `Cross-Origin-Opener-Policy`, `Permissions-Policy`).
- Protects all routes and static assets behind the Google OAuth 2.0 + allowlist Edge Function (see [google-auth-setup.md](./google-auth-setup.md)).
- Includes a SPA fallback redirect (`/* -> /index.html`, status `200`) so client-side Blazor routes (`/private`, `/tools/token-generator`) resolve properly on direct navigation or page refresh once authenticated.

### GitHub Actions Production Deploy (`.github/workflows/deploy-netlify.yml`)
- Triggers automatically on `push` to `main` (when PRs are merged) and manually via `workflow_dispatch`.
- Runs `dotnet restore`, `dotnet build --configuration Release --no-restore -warnaserror`, `dotnet test`, and `node --test tests/edge/google-auth-core.test.ts`, then runs `npx --yes netlify-cli deploy --prod --context production` so `netlify.toml` publishes `release/wwwroot` and bundles `netlify/edge-functions/google-auth.ts` atomically.
- Required GitHub Actions settings (**Settings → Secrets and variables → Actions**):
  - `NETLIFY_AUTH_TOKEN` *(Secret)* — Netlify Personal Access Token.
  - `NETLIFY_SITE_ID` *(Secret or Variable)* — Netlify Project/Site ID.
- **Avoid duplicate/competing deploys:** If the Netlify project also has native Git Continuous Deployment connected, stop/unlink Netlify's built-in Git builds (**Project configuration → Build & deploy → Continuous deployment → Stop builds**) so pushes to `main` do not run duplicate builds or overwrite GitHub Actions CLI deploys.
