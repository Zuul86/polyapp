$missingRequired = $false

function Write-ToolStatus {
    param(
        [string]$Name,
        [string]$Status
    )
    Write-Output ("{0,-10} {1}" -f "${Name}:", $Status)
}

function Test-SimpleTool {
    param(
        [string]$Name,
        [bool]$Required,
        [scriptblock]$VersionBlock
    )
    $cmd = Get-Command $Name -ErrorAction SilentlyContinue
    if ($cmd) {
        $ver = (& $VersionBlock 2>&1 | Select-Object -First 1)
        Write-ToolStatus $Name "$ver"
    }
    elseif ($Required) {
        Write-ToolStatus $Name "MISSING (required)"
        $script:missingRequired = $true
    }
    else {
        Write-ToolStatus $Name "MISSING (optional)"
    }
}

$dotnetCmd = Get-Command dotnet -ErrorAction SilentlyContinue
if ($dotnetCmd) {
    $dotnetVer = (dotnet --version 2>&1 | Select-Object -First 1)
    $sdks = dotnet --list-sdks 2>$null
    if ($sdks -match '^10\.') {
        Write-ToolStatus 'dotnet' "$dotnetVer (.NET 10 SDK found)"
    }
    else {
        Write-ToolStatus 'dotnet' "$dotnetVer (MISSING .NET 10 SDK - required)"
        $missingRequired = $true
    }
}
else {
    Write-ToolStatus 'dotnet' 'MISSING (required)'
    $missingRequired = $true
}

Test-SimpleTool -Name 'node' -Required $true -VersionBlock { node --version }
Test-SimpleTool -Name 'npm' -Required $true -VersionBlock { npm --version }

$funcCmd = Get-Command func -ErrorAction SilentlyContinue
if ($funcCmd) {
    $funcVer = (func --version 2>&1 | Select-Object -First 1)
    if ("$funcVer" -match '^4\.') {
        Write-ToolStatus 'func' "$funcVer"
    }
    else {
        Write-ToolStatus 'func' "$funcVer (expected v4.x - required)"
        $missingRequired = $true
    }
}
else {
    Write-ToolStatus 'func' 'MISSING (required)'
    $missingRequired = $true
}

Test-SimpleTool -Name 'azurite' -Required $true -VersionBlock { azurite --version }
Test-SimpleTool -Name 'git' -Required $true -VersionBlock { git --version }
Test-SimpleTool -Name 'az' -Required $false -VersionBlock { az version --output tsv --query '"azure-cli"' }
Test-SimpleTool -Name 'gh' -Required $false -VersionBlock { gh --version }

if ($missingRequired) {
    Write-Error "One or more required tools are missing. See docs/setup-windows.md."
    exit 1
}

Write-Output ""
Write-Output "All required tools are installed."
