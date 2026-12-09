# Main.ps1 - Automation Minecraft Internet Bar
# PowerShell 5.1+ entry point with in-memory C# compilation (Add-Type)

$OutputEncoding = [System.Text.Encoding]::UTF8
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8
[Console]::InputEncoding = [System.Text.Encoding]::UTF8
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12

$ErrorActionPreference = "Continue"

$repoUrl = "https://github.com/Lynstria/AutomationMinecraftInternetBar/archive/refs/heads/main.zip"
$repoZip = Join-Path $env:TEMP "repo_main.zip"
$tempRepoDir = Join-Path $env:TEMP "AutomationMinecraftInternetBar-main"

$essentialRelPaths = @(
    "src\Core\NetClient.cs",
    "src\TL1\Tl1Pipeline.cs",
    "src\TL1\Tl1HostSwitcher.cs",
    "src\TL2\Tl2CryptoAuth.cs",
    "src\TL2\Tl2Drive.cs",
    "src\TL1\minecraft_tlauncher_java_config.json"
)

function Test-RepoFiles {
    param([string]$BaseDir)
    if ([string]::IsNullOrWhiteSpace($BaseDir) -or -not (Test-Path -LiteralPath $BaseDir -PathType Container)) {
        return $false
    }
    foreach ($rel in $essentialRelPaths) {
        if (-not (Test-Path -LiteralPath (Join-Path $BaseDir $rel) -PathType Leaf)) {
            return $false
        }
    }
    return $true
}

$isRemote = $true
$repoDir = $tempRepoDir

if (Test-RepoFiles -BaseDir $PSScriptRoot) {
    $isRemote = $false
    $repoDir = $PSScriptRoot
    Write-Host "Using local repository: $repoDir" -ForegroundColor Green
} else {
    Write-Host "Downloading latest repository..." -ForegroundColor Cyan
    try {
        Invoke-WebRequest -Uri $repoUrl -OutFile $repoZip -Headers @{ "User-Agent" = "Mozilla/5.0" } -UseBasicParsing -TimeoutSec 300 -ErrorAction Stop
        if (Test-Path -LiteralPath $repoDir) {
            Remove-Item -LiteralPath $repoDir -Recurse -Force -ErrorAction SilentlyContinue
        }
        Expand-Archive -LiteralPath $repoZip -DestinationPath $env:TEMP -Force -ErrorAction Stop

        $missing = $false
        foreach ($rel in $essentialRelPaths) {
            $target = Join-Path $repoDir $rel
            if (-not (Test-Path -LiteralPath $target -PathType Leaf)) {
                Write-Host "Missing file: $target" -ForegroundColor Red
                $missing = $true
            }
        }
        if ($missing) {
            Write-Host "Repository is missing required files. Check GitHub repo." -ForegroundColor Red
            exit 1
        }
        Write-Host "Repository ready: $repoDir" -ForegroundColor Green
    } catch {
        Write-Host "Failed to download/extract repository: $_" -ForegroundColor Red
        exit 1
    }
}

if (-not ([System.Management.Automation.PSTypeName]'Amib.App').Type) {
    Write-Host "Compiling C# modules..." -ForegroundColor Cyan
    try {
        $csFiles = @(
            "src\Core\NetClient.cs",
            "src\TL1\Tl1Pipeline.cs",
            "src\TL1\Tl1HostSwitcher.cs",
            "src\TL2\Tl2CryptoAuth.cs",
            "src\TL2\Tl2Drive.cs"
        )
        $usingSet = New-Object 'System.Collections.Generic.HashSet[string]' ([System.StringComparer]::Ordinal)
        $usingList = New-Object 'System.Collections.Generic.List[string]'
        $bodyBuilder = New-Object 'System.Text.StringBuilder'

        foreach ($rel in $csFiles) {
            $fullPath = Join-Path $repoDir $rel
            $content = [System.IO.File]::ReadAllText($fullPath, [System.Text.Encoding]::UTF8)
            $lines = $content -split "`r?`n"
            [void]$bodyBuilder.AppendLine("// --- $rel ---")
            foreach ($line in $lines) {
                if ($line -match '^\s*using\s+[^\(;]+;\s*$') {
                    $trimmed = $line.Trim()
                    if ($usingSet.Add($trimmed)) {
                        [void]$usingList.Add($trimmed)
                    }
                } else {
                    [void]$bodyBuilder.AppendLine($line)
                }
            }
        }

        $combinedCs = ($usingList -join [Environment]::NewLine) + [Environment]::NewLine + [Environment]::NewLine + $bodyBuilder.ToString()
        Add-Type -TypeDefinition $combinedCs -ReferencedAssemblies @(
            "System.Net.Http",
            "System.IO.Compression",
            "System.IO.Compression.FileSystem",
            "System.Web.Extensions",
            "System.Core"
        ) -ErrorAction Stop
    } catch {
        Write-Host "Compilation failed: $_" -ForegroundColor Red
        exit 1
    }
}

$exitCode = 0
try {
    $exitCode = [Amib.App]::Run($repoDir)
} catch {
    Write-Host "Application error: $_" -ForegroundColor Red
    $exitCode = 1
}

Write-Host ""
Write-Host "1. Keep temp files" -ForegroundColor Yellow
Write-Host "2. Delete temp files & repo" -ForegroundColor Yellow
$cleanChoice = Read-Host "Select option (1-2)"

if ($cleanChoice -eq "2") {
    $cleanupTargets = New-Object 'System.Collections.Generic.List[string]'
    [void]$cleanupTargets.Add($repoZip)
    if ($isRemote) {
        [void]$cleanupTargets.Add($repoDir)
    }

    $tl1FileNames = @(
        "Temurin21.zip",
        "versions.zip",
        "Tlauncher-Installer-1.9.5.1.exe",
        "temurin21_extract",
        "versions_extract",
        "mc_path.txt"
    )
    foreach ($name in $tl1FileNames) {
        [void]$cleanupTargets.Add((Join-Path $env:TEMP $name))
    }

    $userDownloads = if ($env:USERPROFILE) { Join-Path $env:USERPROFILE "Downloads" } else { $null }
    if ($userDownloads -and (Test-Path -LiteralPath $userDownloads -PathType Container)) {
        foreach ($name in @("Temurin21.zip", "versions.zip", "Tlauncher-Installer-1.9.5.1.exe")) {
            [void]$cleanupTargets.Add((Join-Path $userDownloads $name))
        }
    }

    foreach ($target in $cleanupTargets) {
        if ($target -and (Test-Path -LiteralPath $target)) {
            Remove-Item -LiteralPath $target -Recurse -Force -ErrorAction SilentlyContinue
        }
    }
    if ($isRemote) {
        Write-Host "Deleted temp files and repo." -ForegroundColor Green
    } else {
        Write-Host "Deleted temp files (local repository preserved)." -ForegroundColor Green
    }
} else {
    Write-Host "Temp files kept." -ForegroundColor Cyan
}

exit $exitCode
