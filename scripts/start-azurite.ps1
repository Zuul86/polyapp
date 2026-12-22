$ErrorActionPreference = 'Stop'

$dir = Join-Path $env:TEMP 'azurite'
New-Item -ItemType Directory -Force -Path $dir | Out-Null

if (-not (Get-Command azurite -ErrorAction SilentlyContinue)) {
    npm install -g azurite
    if ($LASTEXITCODE -ne 0) {
        Write-Error "Failed to install azurite via npm."
        exit $LASTEXITCODE
    }
}

function Test-AzuritePort {
    $client = New-Object System.Net.Sockets.TcpClient
    try {
        $client.Connect('127.0.0.1', 10000)
        return $true
    }
    catch {
        return $false
    }
    finally {
        $client.Dispose()
    }
}

if (-not (Test-AzuritePort)) {
    $debugLog = Join-Path $dir 'debug.log'
    $azuriteCmd = (Get-Command azurite.cmd -ErrorAction SilentlyContinue).Source
    if (-not $azuriteCmd) {
        $azuriteCmd = 'azurite.cmd'
    }
    Start-Process -WindowStyle Hidden -FilePath $azuriteCmd -ArgumentList '--silent', '--location', "`"$dir`"", '--debug', "`"$debugLog`""
    for ($i = 0; $i -lt 50; $i++) {
        if (Test-AzuritePort) {
            break
        }
        Start-Sleep -Milliseconds 200
    }
}

if (-not (Test-AzuritePort)) {
    Write-Error "Azurite failed to start on 127.0.0.1:10000. Check $dir\debug.log."
    exit 1
}

Write-Output "Azurite running on 127.0.0.1:10000"
