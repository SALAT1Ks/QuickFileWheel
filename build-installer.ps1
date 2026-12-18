﻿param(
    [switch]$IncludeTools
)

$ErrorActionPreference = "Stop"

# 1. Clean previous publish output
if (Test-Path "./publish_share") {
    Remove-Item "./publish_share" -Recurse -Force
}

# 2. Publish self-contained single-file executable (works without .NET 10 installed)
$publishArgs = @(
    "publish", "QuickFileWheel.csproj",
    "-c", "Release",
    "-r", "win-x64",
    "--self-contained", "true",
    "-p:PublishSingleFile=true",
    "-p:EnableCompressionInSingleFile=true",
    "-p:IncludeNativeLibrariesForSelfExtract=true",
    "-p:DebugType=None",
    "-o", "./publish_share"
)

& dotnet @publishArgs
if ($LASTEXITCODE -ne 0) {
    throw "dotnet publish failed with exit code $LASTEXITCODE"
}

# 3. Optionally bundle pandoc.exe and ffmpeg.exe into the installer
if ($IncludeTools) {
    $toolsDst = "./publish_share/tools"
    New-Item -ItemType Directory -Force -Path $toolsDst | Out-Null

    foreach ($exe in @("pandoc.exe", "ffmpeg.exe")) {
        $localPath = Join-Path "./tools" $exe
        $cmd = Get-Command $exe -ErrorAction SilentlyContinue

        if (Test-Path $localPath) {
            $found = $localPath
        } elseif ($cmd) {
            $found = $cmd.Source
        } else {
            $found = $null
        }

        if ($found) {
            Write-Host "Adding $exe from $found" -ForegroundColor Green
            Copy-Item $found -Destination (Join-Path $toolsDst $exe) -Force
        } else {
            Write-Warning "$exe not found in ./tools/ or PATH - skipped."
        }
    }
}

# 4. Find Inno Setup compiler (ISCC.exe)
$isccCandidates = @(
    "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
    "${env:ProgramFiles}\Inno Setup 6\ISCC.exe",
    "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe"
)
$iscc = $isccCandidates | Where-Object { Test-Path $_ } | Select-Object -First 1

if (-not $iscc) {
    $isccCmd = Get-Command ISCC.exe -ErrorAction SilentlyContinue
    if ($isccCmd) {
        $iscc = $isccCmd.Source
    }
}

if (-not $iscc) {
    throw "ISCC.exe not found. Install Inno Setup 6: winget install JRSoftware.InnoSetup"
}

# 5. Build Setup.exe
& $iscc "installer.iss"
if ($LASTEXITCODE -ne 0) {
    throw "ISCC.exe failed with exit code $LASTEXITCODE"
}

Write-Host "`nDone! Installer is in .\dist\" -ForegroundColor Cyan
