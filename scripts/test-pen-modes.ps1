#Requires -Version 7.4
<#
.SYNOPSIS
    Verify that each pen receiver can take over the same drawing and undo history.
.EXAMPLE
    ./scripts/test-pen-modes.ps1 -ExePath ./dist/extracted/app/InkStone.App.exe
#>
param([Parameter(Mandatory)][string]$ExePath)

$ErrorActionPreference = 'Stop'
if (![Environment]::Is64BitProcess) { throw 'Run in x64 PowerShell.' }
$exe = (Resolve-Path -LiteralPath $ExePath).Path
$desktop = Get-ChildItem "$env:ProgramFiles/dotnet/shared/Microsoft.WindowsDesktop.App" -Directory |
    Where-Object { ([Version]$_.Name).Major -eq [Environment]::Version.Major } |
    Sort-Object { [Version]$_.Name } -Descending | Select-Object -First 1
foreach ($assembly in 'WindowsBase','UIAutomationTypes','UIAutomationClient') {
    Add-Type -Path (Join-Path $desktop.FullName "$assembly.dll")
}
if (!('PenModeTestInput' -as [type])) { Add-Type -Path "$PSScriptRoot/PenModeTestInput.cs" }
[void][PenModeTestInput]::SetProcessDpiAwarenessContext([IntPtr](-4))
$descendants = [System.Windows.Automation.TreeScope]::Descendants
$name = [System.Windows.Automation.AutomationElement]::NameProperty
$id = [System.Windows.Automation.AutomationElement]::AutomationIdProperty

function Wait-For($description, [scriptblock]$check) {
    $timer = [Diagnostics.Stopwatch]::StartNew()
    do {
        if ($process.HasExited) { throw "Application exited while waiting for $description" }
        $result = & $check
        if ($result) { return $result }
        Start-Sleep -Milliseconds 100
    } while ($timer.Elapsed.TotalSeconds -lt 15)
    throw "Timed out waiting for $description"
}

function Find-Control($property, $value) {
    $query = [System.Windows.Automation.AndCondition]::new(
        $ownProcess, [System.Windows.Automation.PropertyCondition]::new($property, $value))
    Wait-For $value {
        $element = [System.Windows.Automation.AutomationElement]::RootElement.FindFirst($descendants, $query)
        if ($element -and !$element.Current.IsOffscreen) { $element }
    }
}

function Invoke-Control($control) {
    $control.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
}

function Switch-Mode([bool]$enable) {
    $help = Find-Control $name '帮助'
    $help.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern).Expand()
    $item = Find-Control $id 'MenuPenCompatibility'
    $verb = if ($enable) { '启动' } else { '关闭' }
    if ($item.Current.Name -ne "${verb}兼容模式") { throw "Unexpected menu label $($item.Current.Name)" }
    Invoke-Control $item
    Invoke-Control (Find-Control $name $verb)
    [void](Wait-For 'native window ownership' {
        ([PenModeTestInput]::FindNativeSurface($window) -ne [IntPtr]::Zero) -eq $enable
    })
}

function Assert-History([bool]$canUndo, [bool]$canRedo) {
    [void](Wait-For "undo=$canUndo redo=$canRedo" {
        $undo.Current.IsEnabled -eq $canUndo -and $redo.Current.IsEnabled -eq $canRedo
    })
}

# InkStone reads LOCALAPPDATA at startup. Each run gets its own empty gallery.
$testRoot = [IO.Directory]::CreateTempSubdirectory('InkStone-pen-modes-').FullName
$process = $null
try {
    $process = Start-Process -FilePath $exe -WorkingDirectory (Split-Path $exe) -PassThru -WindowStyle Hidden -Environment @{ LOCALAPPDATA = $testRoot }
    $window = Wait-For 'main window' {
        $process.Refresh()
        if ($process.MainWindowHandle -ne [IntPtr]::Zero) { $process.MainWindowHandle }
    }
    [void][PenModeTestInput]::ShowWindow($window, 9)
    [PenModeTestInput]::SwitchToThisWindow($window, $true)
    [void][PenModeTestInput]::SetForegroundWindow($window)
    $ownProcess = [System.Windows.Automation.PropertyCondition]::new(
        [System.Windows.Automation.AutomationElement]::ProcessIdProperty, $process.Id)
    $area = (Find-Control $id 'CanvasSurface').Current.BoundingRectangle
    $undo = Find-Control $id 'BtnTitleUndo'
    $redo = Find-Control $id 'BtnTitleRedo'
    if ([PenModeTestInput]::FindNativeSurface($window) -ne [IntPtr]::Zero) { throw 'Native window exists in default mode' }
    Assert-History $false $false

    [PenModeTestInput]::Stroke($window, [int]($area.X + $area.Width * .45), [int]($area.Y + $area.Height * .46))
    Assert-History $true $false
    Switch-Mode $true
    Invoke-Control $undo
    Assert-History $false $true
    Invoke-Control $redo
    Assert-History $true $false

    [PenModeTestInput]::Stroke($window, [int]($area.X + $area.Width * .53), [int]($area.Y + $area.Height * .58))
    Switch-Mode $false
    Invoke-Control $undo
    Assert-History $true $true
    Invoke-Control $undo
    Assert-History $false $true
    [PenModeTestInput]::Stroke($window, [int]($area.X + $area.Width * .55), [int]($area.Y + $area.Height * .50))
    Assert-History $true $false
    Write-Output 'PASS: native HWND ownership, pen strokes in both modes, cross-mode undo/redo, default receiver restored.'
}
finally {
    if ($process -and !$process.HasExited) {
        [void]$process.CloseMainWindow()
        if (!$process.WaitForExit(10000)) { throw "Test app still running. Its data is in $testRoot" }
    }
    $resolved = (Resolve-Path -LiteralPath $testRoot).Path
    $temp = [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetTempPath())
    if ($resolved -eq $testRoot -and (Split-Path $resolved) -eq $temp -and (Split-Path $resolved -Leaf) -like 'InkStone-pen-modes-*') {
        Remove-Item -LiteralPath $resolved -Recurse -Force
    }
}
