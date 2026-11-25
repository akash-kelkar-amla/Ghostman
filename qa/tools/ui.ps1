<#
.SYNOPSIS
  Cross-platform UI driver helpers for driving the real Ghostman.Desktop window from PowerShell (pwsh)
  on Windows, macOS, and Linux (ADR 0065).
  Dot-source it:  . qa/tools/ui.ps1

  Controls are found by Id (x:Name or AutomationProperties.AutomationId, e.g. UrlBox, SendButton, StatusText)
  or by Name (AutomationProperties.Name or visible text, e.g. a tab header "Body" or a tree item).

.NOTES
  The app runs against a THROW-AWAY data file (GHOSTMAN_DATA) or scratch profile root (GHOSTMAN_HOME),
  never the user's real data.
#>
$script:GhostmanProc = $null
$script:UiPort = 0
$script:UiToken = $null

function script:Invoke-Driver {
    param(
        [string] $Method,
        [string] $Path,
        [object] $Body = $null,
        [switch] $AllowNotFound,
        [string] $OutFile = $null
    )
    if ($script:UiPort -le 0) { throw "Ghostman UI driver is not running. Call Start-Ghostman first." }
    $uri = "http://127.0.0.1:$($script:UiPort)$Path"
    $headers = @{}
    if ($script:UiToken) { $headers['X-Ghostman-Ui-Token'] = $script:UiToken }

    $params = @{
        Method      = $Method
        Uri         = $uri
        Headers     = $headers
        ErrorAction = 'Stop'
    }
    if ($null -ne $Body) {
        $params['ContentType'] = 'application/json; charset=utf-8'
        $params['Body'] = ($Body | ConvertTo-Json -Compress -Depth 5)
    }
    if ($OutFile) {
        $params['OutFile'] = $OutFile
    }

    try {
        return Invoke-RestMethod @params
    }
    catch {
        if ($AllowNotFound -and $_.Exception.Response -and [int]$_.Exception.Response.StatusCode -eq 404) {
            return $null
        }
        throw
    }
}

function script:Build-Query {
    param([hashtable] $Map)
    $parts = foreach ($k in $Map.Keys) {
        $v = $Map[$k]
        if ($null -ne $v -and "$v" -ne '' -and "$v" -ne '-1') {
            "$([Uri]::EscapeDataString($k))=$([Uri]::EscapeDataString("$v"))"
        }
    }
    if ($parts) { '?' + ($parts -join '&') } else { '' }
}

function Start-Ghostman {
    # Starts the built Ghostman.Desktop app (build first: dotnet build) with its own data file or profile root.
    param(
        [string] $DataFile,
        [string] $HomeDir,
        [string] $SharingFile,
        [string] $Repo = (Get-Location).Path
    )
    $exeName = if ($IsWindows) { 'Ghostman.Desktop.exe' } else { 'Ghostman.Desktop' }
    $exe = Join-Path $Repo "src/Ghostman.Desktop/bin/Debug/net10.0/$exeName"
    if (-not (Test-Path $exe)) { throw "Build the app first (dotnet build): $exe not found" }

    $portFile = Join-Path ([System.IO.Path]::GetTempPath()) "ghostman-ui-port-$([Guid]::NewGuid().ToString('N')).txt"
    $token = [Guid]::NewGuid().ToString('N')

    $psi = [System.Diagnostics.ProcessStartInfo]::new($exe)
    $psi.UseShellExecute = $false
    $psi.Environment['GHOSTMAN_UI_PORT'] = '0'
    $psi.Environment['GHOSTMAN_UI_PORT_FILE'] = $portFile
    $psi.Environment['GHOSTMAN_UI_TOKEN'] = $token
    if ($DataFile)    { $psi.Environment['GHOSTMAN_DATA'] = $DataFile }
    if ($HomeDir)     { $psi.Environment['GHOSTMAN_HOME'] = $HomeDir }
    if ($SharingFile) { $psi.Environment['GHOSTMAN_SHARING'] = $SharingFile }

    $script:UiToken = $token
    $script:UiPort = 0
    $script:GhostmanProc = [System.Diagnostics.Process]::Start($psi)

    $deadline = (Get-Date).AddSeconds(20)
    while ((Get-Date) -lt $deadline) {
        if ($script:GhostmanProc.HasExited) {
            throw "Ghostman.Desktop exited early with code $($script:GhostmanProc.ExitCode)"
        }
        if (Test-Path $portFile) {
            $raw = (Get-Content $portFile -Raw -ErrorAction SilentlyContinue)
            if ($raw -and [int]::TryParse($raw.Trim(), [ref]$script:UiPort) -and $script:UiPort -gt 0) {
                try {
                    $wins = Invoke-Driver -Method 'GET' -Path '/windows'
                    if ($wins -and @($wins).Count -gt 0) { break }
                } catch { }
            }
        }
        Start-Sleep -Milliseconds 150
    }
    try { Remove-Item $portFile -Force -ErrorAction SilentlyContinue } catch { }
    if ($script:UiPort -le 0) { throw "Timed out waiting for Ghostman.Desktop UI driver" }
    $script:GhostmanProc
}

function Stop-Ghostman {
    # -Graceful closes the window like a user would (the app saves its data and UI state on close).
    param([switch] $Graceful)
    if (-not $script:GhostmanProc -or $script:GhostmanProc.HasExited) {
        $script:UiPort = 0
        return
    }
    if ($Graceful -and $script:UiPort -gt 0) {
        try { Invoke-Driver -Method 'POST' -Path '/close' -Body @{} | Out-Null } catch { }
        $script:GhostmanProc.WaitForExit(8000) | Out-Null
    }
    if (-not $script:GhostmanProc.HasExited) { $script:GhostmanProc.Kill() }
    $script:UiPort = 0
}

function Get-GhostmanWindows {
    Invoke-Driver -Method 'GET' -Path '/windows'
}

function Find-Ui {
    param([string] $Id, [string] $Name, [string] $Type, [int] $Window = -1, [switch] $IncludeHidden)
    $qs = Build-Query @{ id = $Id; name = $Name; type = $Type; window = $Window; includeHidden = $(if ($IncludeHidden) { 'true' } else { $null }) }
    Invoke-Driver -Method 'GET' -Path "/find$qs" -AllowNotFound
}

function Wait-Ui {
    param([string] $Id, [string] $Name, [string] $Type, [int] $Seconds = 10, [int] $Window = -1)
    $deadline = (Get-Date).AddSeconds($Seconds)
    do {
        $e = Find-Ui -Id $Id -Name $Name -Type $Type -Window $Window
        if ($e) { return $e }
        Start-Sleep -Milliseconds 150
    } while ((Get-Date) -lt $deadline)
    $null
}

function Get-UiText {
    param([string] $Id, [string] $Name, [string] $Type, [int] $Window = -1)
    $qs = Build-Query @{ id = $Id; name = $Name; type = $Type; window = $Window }
    $res = Invoke-Driver -Method 'GET' -Path "/text$qs" -AllowNotFound
    if ($null -eq $res) { return $null }
    $res.value
}

function Get-UiState {
    param([string] $Id, [string] $Name, [string] $Type, [int] $Window = -1)
    $qs = Build-Query @{ id = $Id; name = $Name; type = $Type; window = $Window }
    Invoke-Driver -Method 'GET' -Path "/state$qs" -AllowNotFound
}

function Set-UiText {
    # Sets a text box or CodeEditor value directly (fast; does not exercise key handling - use Send-Keys for that).
    param([string] $Id, [string] $Text, [string] $Name, [string] $Type, [int] $Window = -1)
    $body = @{ id = $Id; name = $Name; type = $Type; text = $Text }
    if ($Window -ge 0) { $body['window'] = $Window }
    Invoke-Driver -Method 'POST' -Path '/set-text' -Body $body | Out-Null
}

function Invoke-Ui {
    # Presses a button / selects a tab or list/tree item, by Id or visible Name.
    param([string] $Id, [string] $Name, [string] $Type, [int] $Window = -1)
    $body = @{ id = $Id; name = $Name; type = $Type }
    if ($Window -ge 0) { $body['window'] = $Window }
    Invoke-Driver -Method 'POST' -Path '/invoke' -Body $body | Out-Null
}

function Select-Combo {
    # Picks an item (by its text or index) in a ComboBox.
    param([string] $Id, [string] $Item, [string] $Name, [int] $Index = -1, [int] $Window = -1)
    $body = @{ id = $Id; name = $Name; item = $Item }
    if ($Index -ge 0) { $body['index'] = $Index }
    if ($Window -ge 0) { $body['window'] = $Window }
    Invoke-Driver -Method 'POST' -Path '/select' -Body $body | Out-Null
}

function Expand-Ui {
    # Expands (or collapses with -Collapse) a TreeViewItem, Expander, or ComboBox.
    param([string] $Id, [string] $Name, [string] $Type, [switch] $Collapse, [int] $Window = -1)
    $body = @{ id = $Id; name = $Name; type = $Type; expand = (-not $Collapse) }
    if ($Window -ge 0) { $body['window'] = $Window }
    Invoke-Driver -Method 'POST' -Path '/expand' -Body $body | Out-Null
}

function Focus-Ui {
    param([string] $Id, [string] $Name, [string] $Type, [int] $Window = -1)
    $body = @{ id = $Id; name = $Name; type = $Type }
    if ($Window -ge 0) { $body['window'] = $Window }
    Invoke-Driver -Method 'POST' -Path '/focus' -Body $body | Out-Null
    Start-Sleep -Milliseconds 100
}

function Send-Keys {
    # Keystrokes to the focused control (SendKeys syntax: ^ = Ctrl, + = Shift, % = Alt, {ENTER}, {TAB}, {ESC}; braces as {{} and {}}).
    param([string] $Keys, [int] $Window = -1)
    $body = @{ keys = $Keys }
    if ($Window -ge 0) { $body['window'] = $Window }
    Invoke-Driver -Method 'POST' -Path '/keys' -Body $body | Out-Null
    Start-Sleep -Milliseconds 150
}

function Resize-Ghostman {
    param([int] $Width, [int] $Height, [int] $X = -1, [int] $Y = -1, [int] $Window = 0)
    $body = @{ width = $Width; height = $Height; window = $Window }
    if ($X -ge 0 -and $Y -ge 0) { $body['x'] = $X; $body['y'] = $Y }
    Invoke-Driver -Method 'POST' -Path '/resize' -Body $body | Out-Null
}

function Save-Screenshot {
    # Captures ONLY the app window's own pixels via Avalonia RenderTargetBitmap, never the user's desktop.
    param([string] $Path, [int] $Width = 0, [int] $Height = 0, [int] $Window = 0)
    if ($Width -gt 0 -and $Height -gt 0) {
        Resize-Ghostman -Width $Width -Height $Height -Window $Window
        Start-Sleep -Milliseconds 300
    }
    $dir = Split-Path $Path
    if ($dir) { New-Item -ItemType Directory -Force $dir | Out-Null }
    Invoke-Driver -Method 'GET' -Path "/screenshot?window=$Window" -OutFile $Path | Out-Null
    $Path
}

function Dump-Ui {
    # Lists every visible UI element (id, type, name, enabled, visible) as text: handy evidence and for finding control ids.
    param([string] $Path, [int] $Window = -1, [switch] $IncludeHidden)
    $qs = Build-Query @{ window = $Window; includeHidden = $(if ($IncludeHidden) { 'true' } else { $null }) }
    $all = Invoke-Driver -Method 'GET' -Path "/tree$qs"
    $lines = foreach ($e in $all) {
        '{0,-28} {1,-14} {2} enabled={3} visible={4}' -f $e.id, $e.type, $e.name, $e.enabled, $e.visible
    }
    if ($Path) {
        $dir = Split-Path $Path
        if ($dir) { New-Item -ItemType Directory -Force $dir | Out-Null }
        $lines | Set-Content $Path
    }
    $lines
}
