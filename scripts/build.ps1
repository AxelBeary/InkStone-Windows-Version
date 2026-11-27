#!/usr/bin/env pwsh
<#
.SYNOPSIS
    Unified build script for InkStone Windows (HLSL DXC + Rust inkstone_core.dll + WinUI 3 app).
#>
[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Release',

    [switch]$SkipRust,
    [switch]$SkipApp,
    [switch]$Test,
    [switch]$Clean
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

# Enforce UTF-8 for console I/O and redirected streams
[Console]::InputEncoding = [Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false)
$OutputEncoding = [System.Text.UTF8Encoding]::new($false)

$RepoRoot = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).Path
$CoreDir = Join-Path $RepoRoot 'core'
$CoreManifest = Join-Path $CoreDir 'Cargo.toml'
$AppDir = Join-Path $RepoRoot 'app'
$AppProjDir = Join-Path $AppDir 'InkStone.App'
$AppSln = Join-Path $AppDir 'InkStone.sln'

function Find-DxcExecutable {
    if ($env:INKSTONE_DXC -and (Test-Path -LiteralPath $env:INKSTONE_DXC)) {
        return $env:INKSTONE_DXC
    }

    $preferred = 'C:\Program Files (x86)\Windows Kits\10\bin\10.0.26100.0\x64\dxc.exe'
    if (Test-Path -LiteralPath $preferred) {
        return $preferred
    }

    $kitsRoot = 'C:\Program Files (x86)\Windows Kits\10\bin'
    if (Test-Path -LiteralPath $kitsRoot) {
        $found = Get-ChildItem -LiteralPath $kitsRoot -Directory -ErrorAction SilentlyContinue |
            Sort-Object Name -Descending |
            ForEach-Object { Join-Path $_.FullName 'x64\dxc.exe' } |
            Where-Object { Test-Path -LiteralPath $_ } |
            Select-Object -First 1
        if ($found) { return $found }
    }

    $cmd = Get-Command 'dxc.exe' -ErrorAction SilentlyContinue
    if ($cmd) { return $cmd.Source }

    throw 'Unable to locate dxc.exe. Install Windows 11 SDK (10.0.26100.0) or set INKSTONE_DXC.'
}

function Invoke-Checked {
    param(
        [Parameter(Mandatory)] [string]$FilePath,
        [Parameter(Mandatory)] [string[]]$ArgumentList,
        [string]$WorkingDirectory = $RepoRoot
    )
    Write-Host ">> $FilePath $($ArgumentList -join ' ')" -ForegroundColor Cyan
    Push-Location -LiteralPath $WorkingDirectory
    try {
        & $FilePath @ArgumentList
        if ($LASTEXITCODE -ne 0) {
            throw "Command failed with exit code ${LASTEXITCODE}: $FilePath $($ArgumentList -join ' ')"
        }
    }
    finally {
        Pop-Location
    }
}

$dxcPath = Find-DxcExecutable
$env:INKSTONE_DXC = $dxcPath
Write-Host "InkStone Windows build ($Configuration)" -ForegroundColor Green
Write-Host "  RepoRoot : $RepoRoot"
Write-Host "  DXC      : $dxcPath"

if ($Clean) {
    if (Test-Path -LiteralPath $CoreManifest) {
        Invoke-Checked -FilePath 'cargo' -ArgumentList @('clean', '--manifest-path', $CoreManifest)
    }
    if (Test-Path -LiteralPath $AppSln) {
        Invoke-Checked -FilePath 'dotnet' -ArgumentList @('clean', $AppSln, '-c', $Configuration, '-p:Platform=x64')
    }
}

$rustProfileDir = if ($Configuration -eq 'Release') { 'release' } else { 'debug' }
$dllPath = Join-Path $CoreDir "target\$rustProfileDir\inkstone_core.dll"
$pdbPath = Join-Path $CoreDir "target\$rustProfileDir\inkstone_core.pdb"

if (-not $SkipRust) {
    # Cargo build invokes inkstone-gpu/build.rs which compiles core/shaders/*.hlsl via dxc.exe.
    $cargoBuildArgs = @('build', '--locked', '--manifest-path', $CoreManifest, '-p', 'inkstone-ffi')
    if ($Configuration -eq 'Release') {
        $cargoBuildArgs += '--release'
    }
    Invoke-Checked -FilePath 'cargo' -ArgumentList $cargoBuildArgs

    if (-not (Test-Path -LiteralPath $dllPath)) {
        throw "Expected native library not found at: $dllPath"
    }
    Write-Host "  Native DLL: $dllPath" -ForegroundColor Green

    if ($Test) {
        $cargoTestArgs = @('test', '--locked', '--manifest-path', $CoreManifest, '--workspace')
        if ($Configuration -eq 'Release') {
            $cargoTestArgs += '--release'
        }
        Invoke-Checked -FilePath 'cargo' -ArgumentList $cargoTestArgs
    }

    # Stage DLL for WinUI 3 csproj Content/CopyToOutputDirectory consumption
    if (Test-Path -LiteralPath $AppProjDir) {
        $nativeBinDir = Join-Path $AppProjDir 'NativeBin\x64'
        New-Item -ItemType Directory -Force -Path $nativeBinDir | Out-Null
        Copy-Item -LiteralPath $dllPath -Destination (Join-Path $nativeBinDir 'inkstone_core.dll') -Force
        if (Test-Path -LiteralPath $pdbPath) {
            Copy-Item -LiteralPath $pdbPath -Destination (Join-Path $nativeBinDir 'inkstone_core.pdb') -Force
        }
    }
}

if (-not $SkipApp) {
    if (Test-Path -LiteralPath $AppSln) {
        Invoke-Checked -FilePath 'dotnet' -ArgumentList @(
            'build', $AppSln,
            '-c', $Configuration,
            '-p:Platform=x64'
        )
    }
    else {
        Write-Host "  Note: $AppSln not present yet; skipped WinUI 3 app build." -ForegroundColor Yellow
    }
}

Write-Host 'Build completed successfully.' -ForegroundColor Green
