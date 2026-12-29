# Linux Native Development Setup

Set up the MiniAppHub (`polyapp`) toolchain natively on Linux (Ubuntu/Debian primary).

## 1. Install .NET 10 SDK

On Ubuntu (via the .NET backports PPA):

```bash
sudo add-apt-repository ppa:dotnet/backports
sudo apt update
sudo apt install -y dotnet-sdk-10.0
```

**Fallback (any Linux distro):** Install via Microsoft's install script:

```bash
curl -sSL https://dot.net/v1/dotnet-install.sh -o /tmp/dotnet-install.sh
bash /tmp/dotnet-install.sh --channel 10.0
rm -f /tmp/dotnet-install.sh
```

Add to `~/.bashrc` (or `~/.zshrc`):

```bash
export DOTNET_ROOT="$HOME/.dotnet"
export PATH="$PATH:$DOTNET_ROOT:$DOTNET_ROOT/tools"
```

## 2. Install Node.js LTS & Global Tools

Install Node.js LTS via [`nvm`](https://github.com/nvm-sh/nvm):

```bash
nvm install --lts
```

Then install Azure Functions Core Tools v4 and Azurite globally:

```bash
npm install -g azure-functions-core-tools@4 azurite
```

### Optional CLIs

```bash
# Azure CLI (Debian/Ubuntu)
curl -sL https://aka.ms/InstallAzureCLIDeb | sudo bash

# GitHub CLI (Debian/Ubuntu)
sudo apt install -y gh
```

## 3. Configure `SSL_CERT_DIR` & Trust HTTPS Dev-Certs

On Linux with `.NET 9/10`, `dotnet dev-certs https --trust` writes user certificates to `$HOME/.aspnet/dev-certs/trust` and requires OpenSSL's `SSL_CERT_DIR` to include both that directory and the system cert directory.

Add to `~/.bashrc` (or `~/.zshrc`):

```bash
export SSL_CERT_DIR="$HOME/.aspnet/dev-certs/trust:/usr/lib/ssl/certs"
```

> **Fedora/RHEL:** Use `/etc/pki/tls/certs` instead of `/usr/lib/ssl/certs`:
> `export SSL_CERT_DIR="$HOME/.aspnet/dev-certs/trust:/etc/pki/tls/certs"`

Reload your shell profile (or open a new terminal), then run:

```bash
bash scripts/trust-dev-certs.sh
```

## 4. Create Local Functions Settings

Copy the committed sample file to `src/Dashboard.Api/local.settings.json` (which is gitignored):

```bash
cp src/Dashboard.Api/local.settings.sample.json src/Dashboard.Api/local.settings.json
```

Fill in optional keys (`TableStorageConnectionString`, `TableStorageTableName`, `DashboardApiKey`, `BambuWebhookSecret`, `GoogleAuth__ClientId`, `GoogleAuth__AllowedEmails`, `GoogleAuth__EdgeProxySecret`, `GoogleAuth__RequireAuth`, `APPLICATIONINSIGHTS_CONNECTION_STRING`) only if you need them; leave `TableStorageConnectionString` blank for pre-seeded in-memory data, or set it to `UseDevelopmentStorage=true` to persist to Azurite Table Storage on port `10002`.

## 5. Verify Installation & Build

```bash
bash scripts/check-tools.sh
dotnet build MiniAppHub.slnx --configuration Release -warnaserror
```

## 6. Run Locally

### Option A: VS Code F5
Install the recommended extensions from [.vscode/extensions.json](../.vscode/extensions.json), then run the **"Full Stack (Client + Functions API)"** compound configuration in Run and Debug.

### Option B: CLI

From the repository root:

```bash
# 1. Start Azurite (detached, stores data in /tmp/azurite)
bash scripts/start-azurite.sh

# 2. Start Azure Functions API (http://localhost:7071)
func start --script-root src/Dashboard.Api --port 7071

# 3. In another terminal, start Blazor WASM Client (http://localhost:5215)
dotnet run --project src/Dashboard.Client/Dashboard.Client.csproj --launch-profile http
```

For HTTPS (`https://localhost:7091`), use `--launch-profile https`.

## 7. Troubleshooting

- **`dotnet dev-certs https --trust` exits with code `4` (`PartialTrust`):** Ensure `SSL_CERT_DIR` is exported in your current shell before running `dotnet dev-certs`.
- **Port `10000` already in use:** Probe with `(echo >/dev/tcp/127.0.0.1/10000) >/dev/null 2>&1 && echo "open"`.
- **`local.settings.json` missing after clone:** Re-run `cp src/Dashboard.Api/local.settings.sample.json src/Dashboard.Api/local.settings.json`.
