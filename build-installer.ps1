﻿param(
    [switch]$IncludeTools
)

$ErrorActionPreference = "Stop"

Push-Location $PSScriptRoot
try {
    # 1. Clean previous publish staging folder
    if (Test-Path "./publish_share") {
        Remove-Item "./publish_share" -Recurse -Force
    }

    # 2. Publish self-contained compressed single-file binary (works without .NET 10 installed)
    dotnet publish QuickFileWheel.csproj `
        -c Release `
        -r win-x64 `
        --self-contained true `
        -p:PublishSingleFile=true `
        -p:EnableCompressionInSingleFile=true `
        -p:IncludeNativeLibrariesForSelfExtract=true `
        -p:DebugType=None `
        -o ./publish_share

    if ($LASTEXITCODE -ne 0) {
        throw "dotnet publish завершился с кодом $LASTEXITCODE."
    }

    # 3. Optionally bundle pandoc.exe and ffmpeg.exe into the installer
    if ($IncludeTools) {
        $toolsDst = "./publish_share/tools"
        New-Item -ItemType Directory -Force -Path $toolsDst | Out-Null

        foreach ($exe in @("pandoc.exe", "ffmpeg.exe")) {
            $localPath = Join-Path "./tools" $exe
            $found = $null
            if (Test-Path $localPath) {
                $found = $localPath
            } else {
                $cmd = Get-Command $exe -ErrorAction SilentlyContinue
                if ($cmd) {
                    $found = $cmd.Source
                }
            }

            if ($found) {
                Write-Host "Добавляем $exe из $found" -ForegroundColor Green
                Copy-Item $found -Destination (Join-Path $toolsDst $exe) -Force
            } else {
                Write-Warning "$exe не найден ни в ./tools/, ни в PATH — пропущен."
            }
        }
    }

    # 4. Locate Inno Setup 6 compiler (ISCC.exe)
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
        throw "ISCC.exe не найден. Установите Inno Setup 6: winget install JRSoftware.InnoSetup"
    }

    # 5. Build Setup.exe
    & $iscc "installer.iss"
    if ($LASTEXITCODE -ne 0) {
        throw "ISCC.exe завершился с кодом $LASTEXITCODE."
    }

    Write-Host "`nГотово! Установщик лежит в папке .\dist\" -ForegroundColor Cyan
}
finally {
    Pop-Location
}
