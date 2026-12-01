#!/usr/bin/env pwsh
<#
.SYNOPSIS
    Unified verification, G-Sync audit, and GPU benchmark runner for InkStone Windows.
#>
[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Release',

    [switch]$VerifyOnly,
    [switch]$BenchOnly,
    [switch]$AuditOnly,
    [switch]$SkipBench
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

# Enforce UTF-8 for console I/O and redirected streams
[Console]::InputEncoding = [Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false)
$OutputEncoding = [System.Text.UTF8Encoding]::new($false)

$RepoRoot = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).Path
$CoreDir = Join-Path $RepoRoot 'core'
$CoreManifest = Join-Path $CoreDir 'Cargo.toml'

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

Write-Host "InkStone Windows Test & Benchmark Suite ($Configuration)" -ForegroundColor Green
Write-Host "  RepoRoot : $RepoRoot"
Write-Host "  DXC      : $dxcPath"

$cargoFlags = @('--manifest-path', $CoreManifest)
if ($Configuration -eq 'Release') {
    $cargoFlags += '--release'
}

if (-not $BenchOnly -and -not $AuditOnly) {
    # Only the mode coordinator may depend on both concrete input receivers.
    $appDir = Join-Path $RepoRoot 'app/InkStone.App'
    $receivers = @{
        WinUiPenInput = @('Controls/Input/WinUiPenInput.cs')
        NativePenSurface = @('Controls/Input/NativePenSurface.cs', 'Controls/Input/NativePenSurface.Touch.cs')
    }
    $sourceFiles = @(
        Get-ChildItem -LiteralPath $appDir -File -Filter '*.cs'
        Get-ChildItem -LiteralPath $appDir -Directory -Exclude bin,obj | ForEach-Object {
            Get-ChildItem -LiteralPath $_.FullName -Recurse -File -Filter '*.cs'
        }
    )
    foreach ($file in $sourceFiles) {
        $relative = [IO.Path]::GetRelativePath($appDir, $file.FullName).Replace('\', '/')
        if ($relative -eq 'Controls/CanvasControl.PenInput.cs') { continue }
        $source = Get-Content -Raw -LiteralPath $file.FullName
        foreach ($receiver in $receivers.Keys) {
            if ($relative -notin $receivers[$receiver] -and $source -match "\b$receiver\b") {
                throw "$relative depends on $receiver outside its input boundary."
            }
        }
        if ($relative -notlike 'Controls/Input/*' -and $relative -notlike '*.NativePen.cs' -and
            $source -match '\bNativeUiPen(?:Surface|Actions|Bindings)\b') {
            throw "$relative depends on the native UI pen receiver outside compatibility code."
        }
        if ($relative -like 'Controls/Input/NativeUiPen*.cs' -and
            $source -match '\b(?:CanvasControl|ColorWheelControl|GradientRampControl|LayersPanel|BrushStudioPanel|ColorStudioPanel|GradientPanel|StudioView|FloatingPanelWindow)\b') {
            throw "$relative depends on an application view or control instead of NativeUiPenBindings."
        }
    }
    Write-Host 'PASS: canvas pen receivers and native UI pen bindings are isolated.'
    Invoke-Checked -FilePath 'cargo' -ArgumentList (@('test') + $cargoFlags + @('--workspace'))

    $testsProj = Join-Path $RepoRoot 'app\InkStone.Tests\InkStone.Tests.csproj'
    if (Test-Path -LiteralPath $testsProj) {
        Invoke-Checked -FilePath 'cargo' -ArgumentList (@('build') + $cargoFlags + @('-p', 'inkstone-ffi'))
        Invoke-Checked -FilePath 'dotnet' -ArgumentList @(
            'test', $testsProj,
            '-c', $Configuration,
            '-p:Platform=x64',
            '--verbosity', 'minimal'
        )
    }
}

$benchArgs = @('run') + $cargoFlags + @('-p', 'inkstone-bench', '--')
if ($AuditOnly) {
    $benchArgs += '--audit-gsync'
}
elseif ($BenchOnly) {
    $benchArgs += '--bench'
}
elseif ($VerifyOnly -or $SkipBench) {
    $benchArgs += @('--verify', '--audit-gsync')
}
else {
    $benchArgs += '--all'
}

Invoke-Checked -FilePath 'cargo' -ArgumentList $benchArgs

Write-Host 'All selected InkStone tests and checks passed.' -ForegroundColor Green
