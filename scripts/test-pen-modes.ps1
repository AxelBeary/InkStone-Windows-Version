#Requires -Version 7.4
<#
.SYNOPSIS
    Verify that each pen receiver can take over the same drawing and undo history.
.EXAMPLE
    ./scripts/test-pen-modes.ps1 -ExePath ./dist/extracted/app/InkStone.App.exe
#>
param([Parameter(Mandatory)][string]$ExePath, [switch]$HitTestOnly, [switch]$MenuOnly, [switch]$LiquifyOnly, [switch]$PenV12Only)

$ErrorActionPreference = 'Stop'
if (![Environment]::Is64BitProcess) { throw 'Run in x64 PowerShell.' }
$exe = (Resolve-Path -LiteralPath $ExePath).Path
$desktops = Get-ChildItem "$env:ProgramFiles/dotnet/shared/Microsoft.WindowsDesktop.App" -Directory |
    Sort-Object { [Version]$_.Name } -Descending
$desktop = $desktops | Where-Object { ([Version]$_.Name).Major -eq [Environment]::Version.Major } | Select-Object -First 1
if (!$desktop) { $desktop = $desktops | Where-Object { ([Version]$_.Name).Major -le [Environment]::Version.Major } | Select-Object -First 1 }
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

function Find-Control($property, $value, $controlType) {
    $query = [System.Windows.Automation.AndCondition]::new(
        $ownProcess, [System.Windows.Automation.PropertyCondition]::new($property, $value))
    if ($controlType) {
        $query = [System.Windows.Automation.AndCondition]::new($query, [System.Windows.Automation.PropertyCondition]::new(
            [System.Windows.Automation.AutomationElement]::ControlTypeProperty, $controlType))
    }
    Wait-For $value {
        $element = [System.Windows.Automation.AutomationElement]::RootElement.FindFirst($descendants, $query)
        if ($element -and !$element.Current.IsOffscreen) { $element }
    }
}

function Invoke-Control($control) {
    $control.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
}

function Switch-Mode([bool]$enable, [switch]$Cancel) {
    $help = Find-Control $name '帮助'
    $disableWithPen = !$enable -and !$HitTestOnly
    if ($disableWithPen) { Tap-Control $help }
    else { $help.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern).Expand() }
    $item = Find-Control $id 'MenuPenCompatibility'
    $verb = if ($enable) { '启动' } else { '关闭' }
    if ($item.Current.Name -ne "${verb}兼容模式") { throw "Unexpected menu label $($item.Current.Name)" }
    if ($disableWithPen) {
        $surface = [PenModeTestInput]::FindNativeSurface($window, 'InkStone UI Pen Surface')
        Assert-UiHit $surface $item 1
        Tap-Control $item
        $response = if ($Cancel) { '取消' } else { $verb }
        $confirmation = Find-Control $name $response ([System.Windows.Automation.ControlType]::Button)
        Assert-UiHit $surface $confirmation 1
        Tap-Control $confirmation
        if ($Cancel) {
            Assert-UiHit $surface $help 1
            if ([PenModeTestInput]::FindNativeSurface($window, 'InkStone UI Pen Surface') -ne $surface) {
                throw 'Cancel changed the input mode.'
            }
            return
        }
    } else {
        Invoke-Control $item
        Invoke-Control (Find-Control $name $verb)
    }
    [void](Wait-For 'native window ownership' {
        $canvasNative = [PenModeTestInput]::FindNativeSurface($window) -ne [IntPtr]::Zero
        $uiNative = [PenModeTestInput]::FindNativeSurface($window, 'InkStone UI Pen Surface') -ne [IntPtr]::Zero
        $canvasNative -eq $enable -and $uiNative -eq $enable
    })
}

function Assert-History([bool]$canUndo, [bool]$canRedo, [string]$after = 'application action') {
    [void](Wait-For "undo=$canUndo redo=$canRedo after $after" {
        $undo.Current.IsEnabled -eq $canUndo -and $redo.Current.IsEnabled -eq $canRedo
    })
}

function Get-Center($control) {
    $rect = $control.Current.BoundingRectangle
    @([int]($rect.X + $rect.Width / 2), [int]($rect.Y + $rect.Height / 2))
}

function Assert-UiHit($surface, $control, [int]$expected) {
    $label = $control.Current.AutomationId
    if (!$label) { $label = $control.Current.Name }
    [void](Wait-For "native hit $expected on $label" {
        $x, $y = Get-Center $control
        [PenModeTestInput]::HitTest($surface, $x, $y) -eq $expected
    })
}

function Tap-Control($control, $owner = $window) {
    $x, $y = Get-Center $control
    [PenModeTestInput]::Stroke($owner, $x, $y, 0, 0)
}

function Assert-TopMenuOpens($surface, [string]$title, [string]$entry) {
    $menu = Find-Control $name $title ([System.Windows.Automation.ControlType]::MenuItem)
    Assert-UiHit $surface $menu 1
    Tap-Control $menu
    Assert-TopMenuState $menu ([System.Windows.Automation.ExpandCollapseState]::Expanded)
    [void](Find-Control $name $entry ([System.Windows.Automation.ControlType]::MenuItem))
    $menu
}

function Assert-TopMenuState($menu, $state) {
    $expanded = $menu.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern)
    [void](Wait-For "$($menu.Current.Name) menu state $state" { $expanded.Current.ExpandCollapseState -eq $state })
}

function Test-MouseAndShortcut($control, [bool]$priorUndo, [string]$mode) {
    $x, $y = Get-Center $control
    [PenModeTestInput]::MouseClick($window, $x, $y)
    Assert-History $true $false "$mode mouse click"
    [PenModeTestInput]::UndoShortcut($window)
    Assert-History $priorUndo $true "$mode Ctrl+Z"
}

function Pick-LiquifyMode($picker, [string]$title) {
    Tap-Control $picker
    Tap-Control (Find-Control $name $title ([System.Windows.Automation.ControlType]::MenuItem))
    [void](Wait-For "selected liquify mode $title" {
        $picker.Current.ItemStatus -eq $title
    })
}

function Test-Liquify([string]$inputMode) {
    Write-Output "Checking liquify in $inputMode input mode."
    $x = [int]($area.X + $area.Width * .48)
    $y = [int]($area.Y + $area.Height * .48)
    [PenModeTestInput]::PressKey($window, 0x42) # B
    [PenModeTestInput]::Stroke($window, $x, ($y - 40), 0, 80)
    Assert-History $true $false "$inputMode seed brush stroke"
    [PenModeTestInput]::PressKey($window, 0x51) # Q
    $picker = Find-Control $id 'LiquifyMode'
    $slider = Find-Control $id 'LiquifyDiameterSlider'
    [void](Find-Control $id 'LiquifyDiameter')
    $range = $slider.GetCurrentPattern([System.Windows.Automation.RangeValuePattern]::Pattern)
    $initialSize = $range.Current.Value
    [PenModeTestInput]::PressKey($window, 0xdb) # [
    [void](Wait-For 'liquify diameter decrement' { $range.Current.Value -lt $initialSize })
    [PenModeTestInput]::PressKey($window, 0xdd) # ]
    [void](Wait-For 'liquify diameter restore' { [Math]::Abs($range.Current.Value - $initialSize) -lt .003 })

    [PenModeTestInput]::MouseClick($window, $x, $y)
    [PenModeTestInput]::UndoShortcut($window)
    Assert-History $false $true "$inputMode push click does not create history"
    Invoke-Control $redo
    Assert-History $true $false "$inputMode restored brush stroke"
    [PenModeTestInput]::Stroke($window, ($x - 20), $y, 40, 0)
    [PenModeTestInput]::UndoShortcut($window)
    Assert-History $true $true "$inputMode liquify push and undo"

    Pick-LiquifyMode $picker '膨胀'
    [PenModeTestInput]::Stroke($window, ($x + 8), $y, 0, 0, 0x1b) # Esc during contact
    Assert-History $true $true "$inputMode Esc rolls back a held contact"
    [PenModeTestInput]::MouseClick($window, ($x + 8), $y)
    Assert-History $true $false "$inputMode mouse expand"
    [PenModeTestInput]::UndoShortcut($window)
    Assert-History $true $true "$inputMode expand undo"
    [PenModeTestInput]::UndoShortcut($window)
    Assert-History $false $true "$inputMode clean history"
    Pick-LiquifyMode $picker '推移'
}

function Test-PenTailAndBarrelResize([string]$inputMode) {
    Write-Output "Checking pen-tail eraser & barrel-button brush resize in $inputMode input mode."
    $x = [int]($area.X + $area.Width * .46)
    $y = [int]($area.Y + $area.Height * .46)

    # Ensure clean baseline on Brush tool
    [PenModeTestInput]::PressKey($window, 0x42) # B
    $tipSlider = Find-Control $name '笔尖' ([System.Windows.Automation.ControlType]::Slider)
    $tipRange = $tipSlider.GetCurrentPattern([System.Windows.Automation.RangeValuePattern]::Pattern)

    # 1. Seed a painted stroke, then erase across it with the inverted pen-tail eraser (PEN_FLAG_INVERTED | PEN_FLAG_ERASER)
    [PenModeTestInput]::Stroke($window, $x, $y, 64, 0)
    Assert-History $true $false "$inputMode brush seed before pen-tail erase"

    [PenModeTestInput]::EraserStroke($window, $x, $y, 64, 0)
    [void](Wait-For "$inputMode pen-tail erase tooltip" {
        $undo.Current.IsEnabled -and $undo.Current.HelpText -like '*橡皮擦*'
    })
    # Undo pen-tail erase -> seed brush stroke still on undo stack
    [PenModeTestInput]::UndoShortcut($window)
    Assert-History $true $true "$inputMode undo pen-tail erase keeps prior stroke"
    # Undo seed brush stroke -> clean history
    [PenModeTestInput]::UndoShortcut($window)
    Assert-History $false $true "$inputMode clean history after seed undo"

    # Zero-stickiness check: immediately draw a normal nib stroke and verify it is NOT stuck on eraser
    [PenModeTestInput]::Stroke($window, $x, ($y + 24), 48, 0)
    [void](Wait-For "$inputMode nib stroke after pen-tail lift is not stuck on eraser" {
        $undo.Current.IsEnabled -and $undo.Current.HelpText -notlike '*橡皮擦*'
    })
    [PenModeTestInput]::UndoShortcut($window)
    Assert-History $false $true "$inputMode clean history after zero-stickiness check"

    # 2. Hold-drag brush resize with Alt + stylus barrel button + early Alt release anti-paint guard
    $sizeBefore = $tipRange.Current.Value
    [PenModeTestInput]::BarrelResizeDrag($window, $x, $y, 90, 0, $true, 0)
    [void](Wait-For "$inputMode barrel resize grows brush tip" { $tipRange.Current.Value -gt ($sizeBefore + 0.015) })
    $sizeAfterGrow = $tipRange.Current.Value
    Assert-History $false $true "$inputMode early Alt release during barrel resize creates zero stray strokes"

    # 3. Esc rollback during barrel resize + anti-paint guard (release Alt before Esc so OS Alt+Esc doesn't switch windows)
    [PenModeTestInput]::BarrelResizeDrag($window, $x, $y, 100, 0, $true, 0x1b)
    [void](Wait-For "$inputMode Esc rolls back barrel resize" { [Math]::Abs($tipRange.Current.Value - $sizeAfterGrow) -lt 0.008 })
    Assert-History $false $true "$inputMode Esc during barrel resize creates zero stray strokes"

    # 4. Restore brush tip size downward via barrel drag
    [PenModeTestInput]::BarrelResizeDrag($window, ($x + 90), $y, -90, 0, $false, 0)
    [void](Wait-For "$inputMode barrel resize shrinks brush tip back" { $tipRange.Current.Value -lt ($sizeAfterGrow - 0.01) })
    Assert-History $false $true "$inputMode shrink barrel resize creates zero stray strokes"
}

# InkStone reads LOCALAPPDATA at startup. Each run gets its own empty gallery.
$testRoot = [IO.Directory]::CreateTempSubdirectory('InkStone-pen-modes-').FullName
$process = $null
try {
    $windowStyle = if ($LiquifyOnly -or $PenV12Only) { 'Normal' } else { 'Hidden' }
    $process = Start-Process -FilePath $exe -WorkingDirectory (Split-Path $exe) -PassThru -WindowStyle $windowStyle -Environment @{ LOCALAPPDATA = $testRoot; INKSTONE_SKIP_WHATS_NEW = '1' }
    $window = Wait-For 'main window' {
        $found = [PenModeTestInput]::FindMainWindow($process.Id)
        if ($found -ne [IntPtr]::Zero) { $found }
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
    if ([PenModeTestInput]::FindNativeSurface($window, 'InkStone UI Pen Surface') -ne [IntPtr]::Zero) { throw 'Native UI window exists in default mode' }
    Assert-History $false $false
    if ($LiquifyOnly) {
        [void](Wait-For 'foreground test window' {
            if ([PenModeTestInput]::GetForegroundWindow() -ne $window) {
                [void][PenModeTestInput]::SetForegroundWindow($window)
            }
            [PenModeTestInput]::GetForegroundWindow() -eq $window
        })
        Test-Liquify 'default'
        Switch-Mode $true
        Test-Liquify 'compatibility'
        Write-Output 'PASS: Liquify mode popup, diameter shortcuts, mouse, pen, Esc, and undo in both input routes.'
        return
    }
    if ($PenV12Only) {
        [void](Wait-For 'foreground test window' {
            if ([PenModeTestInput]::GetForegroundWindow() -ne $window) {
                [PenModeTestInput]::SwitchToThisWindow($window, $true)
                [void][PenModeTestInput]::SetForegroundWindow($window)
            }
            [PenModeTestInput]::GetForegroundWindow() -eq $window
        })
        Test-PenTailAndBarrelResize 'default'
        Switch-Mode $true
        Test-PenTailAndBarrelResize 'compatibility'
        Switch-Mode $false
        Write-Output 'PASS: Dual-path pen-tail eraser (zero stickiness) & Alt+barrel hold-drag brush resize (early-release & Esc rollback) in both input routes.'
        return
    }
    if (!$HitTestOnly -and !$MenuOnly) {
        Test-PenTailAndBarrelResize 'default'
        Test-MouseAndShortcut (Find-Control $id 'LayersAddPaintButton') $false 'default mode'
    }

    Switch-Mode $true
    $surface = [PenModeTestInput]::FindNativeSurface($window, 'InkStone UI Pen Surface')
    $wheel = Find-Control $id 'ColorWheelControl'
    $mode = Find-Control $id 'ColorModeHsb'
    $addLayer = Find-Control $id 'LayersAddPaintButton'
    Assert-UiHit $surface $wheel 1
    Assert-UiHit $surface $mode 1
    Assert-UiHit $surface $addLayer 1
    Assert-UiHit $surface (Find-Control $id 'ColorHexBox') -1
    Assert-UiHit $surface (Find-Control $id 'CanvasSurface') -1

    if ($HitTestOnly) {
        Switch-Mode $false
        Write-Output 'PASS: native UI hit testing for color wheel, inspector tab, layer button and canvas pass-through, with both HWNDs removed on disable.'
        return
    }

    $expanded = [System.Windows.Automation.ExpandCollapseState]::Expanded
    $collapsed = [System.Windows.Automation.ExpandCollapseState]::Collapsed
    $fileMenu = Assert-TopMenuOpens $surface '文件' '新建画布…'
    Assert-UiHit $surface $fileMenu 1
    Tap-Control $fileMenu
    Assert-TopMenuState $fileMenu $collapsed

    $fileMenu = Assert-TopMenuOpens $surface '文件' '新建画布…'
    $editMenu = Find-Control $name '编辑' ([System.Windows.Automation.ControlType]::MenuItem)
    Assert-UiHit $surface $editMenu 1
    Tap-Control $editMenu
    Assert-TopMenuState $fileMenu $collapsed
    Assert-TopMenuState $editMenu $expanded
    [void](Find-Control $name '撤销' ([System.Windows.Automation.ControlType]::MenuItem))

    $canUndo = $undo.Current.IsEnabled
    $canRedo = $redo.Current.IsEnabled
    $x = [int]($area.X + $area.Width * .80)
    $y = [int]($area.Y + $area.Height * .60)
    [void](Wait-For 'native hit for a tap outside the menu' { [PenModeTestInput]::HitTest($surface, $x, $y) -eq 1 })
    [PenModeTestInput]::Stroke($window, $x, $y, 0, 0)
    Assert-TopMenuState $editMenu $collapsed
    Assert-History $canUndo $canRedo 'pen tap outside the menu'

    $helpMenu = Assert-TopMenuOpens $surface '帮助' '关闭兼容模式'
    Tap-Control $helpMenu
    Assert-TopMenuState $helpMenu $collapsed
    if ($MenuOnly) {
        Switch-Mode $false -Cancel
        Switch-Mode $false
        Write-Output 'PASS: pen opens, switches and dismisses top menus, and can cancel or confirm leaving compatibility mode.'
        return
    }

    Test-MouseAndShortcut $addLayer $false 'newly enabled compatibility mode'
    $x, $y = Get-Center $wheel
    $oldColor = $wheel.Current.ItemStatus
    [PenModeTestInput]::Stroke($window, $x, $y, 20, 12)
    [void](Wait-For 'pen drag changes the color' { $wheel.Current.ItemStatus -ne $oldColor })
    Tap-Control $mode
    $slider = Find-Control $name 'HSB 色相' ([System.Windows.Automation.ControlType]::Slider)
    $range = $slider.GetCurrentPattern([System.Windows.Automation.RangeValuePattern]::Pattern)
    $rect = $slider.Current.BoundingRectangle
    [PenModeTestInput]::Stroke($window, [int]($rect.X + $rect.Width * .2), [int]($rect.Y + $rect.Height / 2), [int]($rect.Width * .55), 0)
    [void](Wait-For 'native slider reaches its final value' { $range.Current.Value -ge 260 -and $range.Current.Value -le 280 })
    Tap-Control $addLayer
    Assert-History $true $false
    Assert-UiHit $surface $undo 1
    Tap-Control $undo
    Assert-History $false $true 'pen tap on toolbar Undo'
    Assert-UiHit $surface $redo 1
    Tap-Control $redo
    Assert-History $true $false 'pen tap on toolbar Redo'
    Tap-Control $undo
    Assert-History $false $true 'second pen tap on toolbar Undo'

    Tap-Control (Find-Control $id 'LayersMoreActionsButton')
    $addFromMenu = Find-Control $name '新建图层' ([System.Windows.Automation.ControlType]::MenuItem)
    Assert-UiHit $surface $addFromMenu 1
    Tap-Control $addFromMenu
    Assert-History $true $false
    Invoke-Control $undo
    Assert-History $false $true
    Test-MouseAndShortcut $addLayer $false 'compatibility mode after pen input'
    Test-PenTailAndBarrelResize 'compatibility'

    Tap-Control (Find-Control $id 'BtnDetachUpperPanel')
    $floating = Wait-For 'floating panel native UI window' {
        $hwnd = [PenModeTestInput]::GetForegroundWindow()
        if ($hwnd -ne $window -and [PenModeTestInput]::FindNativeSurface($hwnd, 'InkStone UI Pen Surface') -ne [IntPtr]::Zero) { $hwnd }
    }
    $floatingSurface = [PenModeTestInput]::FindNativeSurface($floating, 'InkStone UI Pen Surface')
    $showWheel = Find-Control $id 'ColorModeWheel'
    Assert-UiHit $floatingSurface $showWheel 1
    Tap-Control $showWheel $floating
    $detachedWheel = Find-Control $id 'ColorWheelControl'
    Assert-UiHit $floatingSurface $detachedWheel 1
    $floatingRoot = [System.Windows.Automation.AutomationElement]::FromHandle($floating)
    $floatingRoot.GetCurrentPattern([System.Windows.Automation.WindowPattern]::Pattern).Close()
    [void](Wait-For 'floating panel native window destroyed' {
        [PenModeTestInput]::FindNativeSurface($floating, 'InkStone UI Pen Surface') -eq [IntPtr]::Zero
    })
    [void][PenModeTestInput]::SetForegroundWindow($window)

    Switch-Mode $false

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
    Test-MouseAndShortcut (Find-Control $id 'LayersAddPaintButton') $true 'restored default mode'
    Write-Output 'PASS: pen in the top toolbar, color and inspector actions, mouse and keyboard in both modes, cross-mode pen and undo/redo.'
}
catch {
    Write-Output "Test failure: $($_.Exception.Message)"
    throw
}
finally {
    if ($process -and !$process.HasExited) {
        if ($window -and $window -ne [IntPtr]::Zero) { [PenModeTestInput]::RequestClose($window) }
        else { [void]$process.CloseMainWindow() }
        if (!$process.WaitForExit(10000)) { throw "Test app still running. Its data is in $testRoot" }
    }
    $resolved = (Resolve-Path -LiteralPath $testRoot).Path
    $temp = [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetTempPath())
    if ($resolved -eq $testRoot -and (Split-Path $resolved) -eq $temp -and (Split-Path $resolved -Leaf) -like 'InkStone-pen-modes-*') {
        Remove-Item -LiteralPath $resolved -Recurse -Force
    }
}
