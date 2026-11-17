<#
.SYNOPSIS
  UI Automation helpers for driving the real Ghostman window from PowerShell.
  Dot-source it:  . qa/tools/ui.ps1

  Controls are found by AutomationId (= the x:Name in MainWindow.xaml, e.g. UrlBox, SendButton, StatusText, ResponseBodyColoured)
  or by Name (the visible text, e.g. a tab header "Body" or a button caption).

.NOTES
  The app runs against a THROW-AWAY data file (GHOSTMAN_DATA), never the user's %APPDATA% data.
  WPF text boxes and lists are reached through UIA patterns; use Send-Keys for real typing, shortcuts and focus behaviour.
#>
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Windows.Forms, System.Drawing
Add-Type @"
using System; using System.Runtime.InteropServices;
public class QaWin {
  [StructLayout(LayoutKind.Sequential)] public struct R { public int L, T, Rt, B; }
  [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out R r);
  [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
  [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int c);
  [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr h, IntPtr hdc, uint flags);
  [DllImport("user32.dll")] public static extern bool MoveWindow(IntPtr h, int x, int y, int w, int hgt, bool repaint);
}
"@
$script:UIA = [System.Windows.Automation.AutomationElement]
$script:Scope = [System.Windows.Automation.TreeScope]

function Start-Ghostman {
    # Starts the built app (build first: dotnet build) with its own data file; returns the process.
    param([string] $DataFile, [string] $Repo = (Get-Location).Path)
    $exe = Join-Path $Repo 'src/Ghostman.App/bin/Debug/net10.0-windows/Ghostman.exe'
    if (-not (Test-Path $exe)) {
        $exe = Join-Path $Repo 'src/Ghostman.App/bin/Debug/net8.0-windows/Ghostman.exe'
    }
    if (-not (Test-Path $exe)) { throw "Build the app first (dotnet build): $exe not found" }
    $env:GHOSTMAN_DATA = $DataFile
    $script:GhostmanProc = Start-Process $exe -PassThru
    $deadline = (Get-Date).AddSeconds(20)
    while ($script:GhostmanProc.MainWindowHandle -eq [IntPtr]::Zero -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 200; $script:GhostmanProc.Refresh() }
    [QaWin]::ShowWindow($script:GhostmanProc.MainWindowHandle, 9) | Out-Null
    [QaWin]::SetForegroundWindow($script:GhostmanProc.MainWindowHandle) | Out-Null
    $script:GhostmanProc
}

function Stop-Ghostman {
    # -Graceful closes the window like a user would (the app saves its data and UI state on close).
    param([switch] $Graceful)
    if (-not $script:GhostmanProc -or $script:GhostmanProc.HasExited) { return }
    if ($Graceful) { $script:GhostmanProc.CloseMainWindow() | Out-Null; $script:GhostmanProc.WaitForExit(8000) | Out-Null }
    if (-not $script:GhostmanProc.HasExited) { $script:GhostmanProc.Kill() }
}

function Get-Root { $script:UIA::FromHandle($script:GhostmanProc.MainWindowHandle) }

function Find-Ui {
    param([string] $Id, [string] $Name, [string] $Type)
    $conds = @()
    if ($Id)   { $conds += [System.Windows.Automation.PropertyCondition]::new($script:UIA::AutomationIdProperty, $Id) }
    if ($Name) { $conds += [System.Windows.Automation.PropertyCondition]::new($script:UIA::NameProperty, $Name) }
    if ($Type) { $conds += [System.Windows.Automation.PropertyCondition]::new($script:UIA::ControlTypeProperty, [System.Windows.Automation.ControlType]::($Type)) }
    $cond = if ($conds.Count -eq 1) { $conds[0] } else { [System.Windows.Automation.AndCondition]::new([System.Windows.Automation.Condition[]]$conds) }
    (Get-Root).FindFirst($script:Scope::Descendants, $cond)
}

function Wait-Ui {
    param([string] $Id, [string] $Name, [string] $Type, [int] $Seconds = 10)
    $deadline = (Get-Date).AddSeconds($Seconds)
    do { $e = Find-Ui -Id $Id -Name $Name -Type $Type; if ($e) { return $e }; Start-Sleep -Milliseconds 150 } while ((Get-Date) -lt $deadline)
    $null
}

function Get-UiText {
    param([string] $Id)
    $e = Find-Ui -Id $Id; if (-not $e) { return $null }
    $vp = $null
    if ($e.TryGetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern, [ref]$vp)) { return $vp.Current.Value }
    $tp = $null
    if ($e.TryGetCurrentPattern([System.Windows.Automation.TextPattern]::Pattern, [ref]$tp)) { return $tp.DocumentRange.GetText(-1) }
    $e.Current.Name
}

function Set-UiText {
    # Sets a text box's value directly (fast; does not exercise key handling - use Send-Keys for that).
    param([string] $Id, [string] $Text)
    (Find-Ui -Id $Id).GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue($Text)
}

function Invoke-Ui {
    # Presses a button / selects a tab or list item, by AutomationId or visible Name.
    param([string] $Id, [string] $Name, [string] $Type)
    $e = Find-Ui -Id $Id -Name $Name -Type $Type; if (-not $e) { throw "Not found: $Id $Name" }
    $p = $null
    if ($e.TryGetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern, [ref]$p)) { $p.Invoke() }
    elseif ($e.TryGetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern, [ref]$p)) { $p.Select() }
    elseif ($e.TryGetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern, [ref]$p)) { $p.Toggle() }
    else { throw "Nothing to invoke on $Id $Name" }
}

function Select-Combo {
    # Picks an item (by its text) in a ComboBox.
    param([string] $Id, [string] $Item)
    $e = Find-Ui -Id $Id; $e.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern).Expand(); Start-Sleep -Milliseconds 250
    $row = (Get-Root).FindFirst($script:Scope::Descendants, [System.Windows.Automation.PropertyCondition]::new($script:UIA::NameProperty, $Item))
    if (-not $row) { $row = [System.Windows.Automation.AutomationElement]::RootElement.FindFirst($script:Scope::Descendants, [System.Windows.Automation.PropertyCondition]::new($script:UIA::NameProperty, $Item)) }
    if (-not $row) { throw "Item '$Item' not in $Id" }
    $row.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
    try { $e.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern).Collapse() } catch { }
}

function Focus-Ui { param([string] $Id) [QaWin]::SetForegroundWindow($script:GhostmanProc.MainWindowHandle) | Out-Null; (Find-Ui -Id $Id).SetFocus(); Start-Sleep -Milliseconds 150 }

function Send-Keys {
    # Real keystrokes to the focused control (SendKeys syntax: ^ = Ctrl, + = Shift, % = Alt, {ENTER}, {TAB}; braces typed as {{} and {}}).
    param([string] $Keys)
    [QaWin]::SetForegroundWindow($script:GhostmanProc.MainWindowHandle) | Out-Null
    try {
        [System.Windows.Forms.SendKeys]::SendWait($Keys)
    } catch {
        try { [System.Windows.Forms.SendKeys]::Send($Keys) } catch { }
    }
    Start-Sleep -Milliseconds 150
}

function Save-Screenshot {
    # Captures ONLY the app window's own pixels (PrintWindow), never other windows that overlap it - screenshots are published
    # with issues, so nothing from the user's desktop may end up in them. The window must not be minimized.
    param([string] $Path, [int] $Width = 0, [int] $Height = 0)
    $h = $script:GhostmanProc.MainWindowHandle
    [QaWin]::ShowWindow($h, 9) | Out-Null
    if ($Width -gt 0) { [QaWin]::MoveWindow($h, 20, 20, $Width, $Height, $true) | Out-Null }
    Start-Sleep -Milliseconds 400
    $r = New-Object QaWin+R; [QaWin]::GetWindowRect($h, [ref]$r) | Out-Null
    $bmp = New-Object System.Drawing.Bitmap ($r.Rt - $r.L), ($r.B - $r.T)
    $g = [System.Drawing.Graphics]::FromImage($bmp); $hdc = $g.GetHdc()
    [QaWin]::PrintWindow($h, $hdc, 2) | Out-Null     # 2 = PW_RENDERFULLCONTENT (needed for WPF)
    $g.ReleaseHdc($hdc); $g.Dispose()
    New-Item -ItemType Directory -Force (Split-Path $Path) | Out-Null
    $bmp.Save($Path); $Path
}

function Dump-Ui {
    # Lists every automation element (id, type, name, enabled) as text: handy evidence and for finding control ids.
    param([string] $Path)
    $all = (Get-Root).FindAll($script:Scope::Descendants, [System.Windows.Automation.Condition]::TrueCondition)
    $lines = foreach ($e in $all) { '{0,-28} {1,-14} {2} enabled={3} offscreen={4}' -f $e.Current.AutomationId, $e.Current.ControlType.ProgrammaticName.Replace('ControlType.', ''), $e.Current.Name, $e.Current.IsEnabled, $e.Current.IsOffscreen }
    if ($Path) { New-Item -ItemType Directory -Force (Split-Path $Path) | Out-Null; $lines | Set-Content $Path }
    $lines
}
