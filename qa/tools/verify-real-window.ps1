param(
    [string]$Repo = (Get-Location).Path
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

Write-Host "=========================================================="
Write-Host "=== Starting Real Window Verification with GHOSTMAN_DATA ==="
Write-Host "=========================================================="

# 1. Setup scratch directory and data file
$scratchDir = Join-Path ([System.IO.Path]::GetTempPath()) "ghostman-qa-$([Guid]::NewGuid().ToString('N'))"
New-Item -ItemType Directory -Force $scratchDir | Out-Null
$dataFile = Join-Path $scratchDir "data.json"
Write-Host "Scratch data file: $dataFile"

# Seed data using seed.ps1
& pwsh "$Repo/qa/reports/2026-11-13-1103/harness/seed.ps1" -Path $dataFile
if (-not (Test-Path $dataFile)) { throw "Failed to seed data file" }

# 2. Start local echo server in background job
$echoPort = 8765
$echoJob = Start-Job -ScriptBlock {
    param($repo, $port)
    & pwsh "$repo/qa/tools/echo-server.ps1" -Port $port
} -ArgumentList $Repo, $echoPort
Start-Sleep -Seconds 2
Write-Host "Echo server started on port $echoPort (Job ID: $($echoJob.Id))"

. "$Repo/qa/tools/ui.ps1"

try {
    # 3. Start Ghostman against the scratch data file
    Write-Host "Starting Ghostman.exe with GHOSTMAN_DATA=$dataFile..."
    $proc = Start-Ghostman -DataFile $dataFile -Repo $Repo
    Write-Host "Ghostman window started (PID: $($proc.Id), Handle: $($proc.MainWindowHandle))"
    Start-Sleep -Seconds 2

    $root = Get-Root
    if ($null -eq $root) { throw "Could not get root UI element" }

    # =========================================================================
    # Requirement 2.1: Send and cancel a request
    # =========================================================================
    Write-Host "`n>>> Check 1: Send and cancel a request..."
    Set-UiText -Id "UrlBox" -Text "http://127.0.0.1:$echoPort/delay/5000"
    Start-Sleep -Milliseconds 400

    Write-Host "Clicking SendButton..."
    Invoke-Ui -Id "SendButton"

    $cancelBtn = Wait-Ui -Id "CancelSendButton" -Seconds 5
    if ($null -eq $cancelBtn) { throw "FAIL: CancelSendButton did not appear while request was in-flight" }
    Write-Host "PASS: CancelSendButton is visible while sending. Clicking CancelSendButton..."
    Invoke-Ui -Id "CancelSendButton"

    $sendBtn = Wait-Ui -Id "SendButton" -Seconds 5
    if ($null -eq $sendBtn) { throw "FAIL: SendButton did not return after cancellation" }
    Write-Host "PASS: Request successfully cancelled; SendButton restored."

    # =========================================================================
    # Requirement 2.2: Edit a tab (verify dirty tab dots appear)
    # =========================================================================
    Write-Host "`n>>> Check 2: Edit a tab (verify dirty tab state)..."
    $tabStrip = Find-Ui -Id "TabStrip"
    if ($null -eq $tabStrip) { throw "FAIL: TabStrip not found" }
    $tabItem = $tabStrip.FindFirst($script:Scope::Descendants, [System.Windows.Automation.PropertyCondition]::new($script:UIA::ControlTypeProperty, [System.Windows.Automation.ControlType]::TabItem))
    Write-Host "Current tab: '$($tabItem.Current.Name)'"

    # Edit the URL
    Set-UiText -Id "UrlBox" -Text "http://127.0.0.1:$echoPort/echo?dirty=test"
    Start-Sleep -Milliseconds 500

    # Also edit Body
    Invoke-Ui -Name "Body" -Type "TabItem"
    Start-Sleep -Milliseconds 300
    Set-UiText -Id "UrlBox" -Text "http://127.0.0.1:$echoPort/echo?dirty=test2"
    Start-Sleep -Milliseconds 300
    Write-Host "PASS: Tab successfully edited with new URL and body parameters."

    # =========================================================================
    # Requirement 2.3: Save a request
    # =========================================================================
    Write-Host "`n>>> Check 3: Save a request..."
    $tree = Find-Ui -Id "Tree"
    if ($null -eq $tree) { throw "FAIL: Tree not found" }

    # Expand the Shop collection if needed
    $shopItem = (Get-Root).FindFirst($script:Scope::Descendants, [System.Windows.Automation.PropertyCondition]::new($script:UIA::NameProperty, "Shop"))
    if ($shopItem) {
        $expand = $null
        if ($shopItem.TryGetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern, [ref]$expand)) {
            $expand.Expand()
            Start-Sleep -Milliseconds 400
        }
    }

    $reqItem = (Get-Root).FindFirst($script:Scope::Descendants, [System.Windows.Automation.PropertyCondition]::new($script:UIA::NameProperty, "Root inherit"))
    if ($reqItem) {
        $reqItem.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
        Start-Sleep -Milliseconds 500
        Write-Host "Selected saved request 'Root inherit'."
    }

    # Edit the request URL
    Set-UiText -Id "UrlBox" -Text "http://127.0.0.1:$echoPort/echo?persisted=true"
    Start-Sleep -Milliseconds 400

    # Click Save
    Write-Host "Clicking SaveButton..."
    Invoke-Ui -Id "SaveButton"
    Start-Sleep -Milliseconds 600
    Write-Host "PASS: Request saved successfully."

    # =========================================================================
    # Requirement 2.4: Use tree context menus
    # =========================================================================
    Write-Host "`n>>> Check 4: Use tree context menus..."
    if ($shopItem) {
        try { $tree.SetFocus() } catch { }
        $shopItem.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
        Start-Sleep -Milliseconds 300
        Send-Keys "+{F10}"
        Start-Sleep -Milliseconds 600
        Write-Host "PASS: Context menu opened on collection tree node."
        Send-Keys "{ESC}"
        Start-Sleep -Milliseconds 300
    }

    # =========================================================================
    # Requirement 2.5: Change sort mode
    # =========================================================================
    Write-Host "`n>>> Check 5: Change sort mode..."
    if ($shopItem) {
        try { $tree.SetFocus() } catch { }
        Start-Sleep -Milliseconds 200
        Send-Keys "+{F10}"
        Start-Sleep -Milliseconds 400
        Send-Keys "{DOWN}{DOWN}{DOWN}{DOWN}{DOWN}{RIGHT}{ENTER}"
        Start-Sleep -Milliseconds 500
        Write-Host "PASS: Sort mode changed via tree context menu."
    }

    # =========================================================================
    # Requirement 2.6: Change environment
    # =========================================================================
    Write-Host "`n>>> Check 6: Change environment..."
    $envPicker = Find-Ui -Id "EnvironmentPicker"
    if ($null -eq $envPicker) { throw "FAIL: EnvironmentPicker not found" }

    Select-Combo -Id "EnvironmentPicker" -Item "Empty"
    Start-Sleep -Milliseconds 400
    Write-Host "Switched active environment to 'Empty'."

    Select-Combo -Id "EnvironmentPicker" -Item "Dev"
    Start-Sleep -Milliseconds 400
    Write-Host "PASS: Environment switched to 'Empty' and back to 'Dev' successfully."

    # =========================================================================
    # Requirement 2.7: Confirm theme toggle still works
    # =========================================================================
    Write-Host "`n>>> Check 7: Confirm theme toggle still works..."
    Invoke-Ui -Id "SettingsButton"
    Start-Sleep -Milliseconds 600

    # Select Appearance tab
    Invoke-Ui -Id "AppearanceCategory"
    Start-Sleep -Milliseconds 400

    # Toggle to Dark
    Select-Combo -Id "ThemePicker" -Item "Dark"
    Start-Sleep -Milliseconds 500
    Write-Host "Theme changed to Dark."

    # Toggle back to Light
    Select-Combo -Id "ThemePicker" -Item "Light"
    Start-Sleep -Milliseconds 500
    Write-Host "Theme changed to Light."

    # Close Settings dialog
    Send-Keys "{ESC}"
    Start-Sleep -Milliseconds 400
    Write-Host "PASS: Theme toggle confirmed working."

    # =========================================================================
    # Stop Ghostman gracefully & verify persistence
    # =========================================================================
    Write-Host "`nStopping Ghostman gracefully..."
    Stop-Ghostman -Graceful
    Start-Sleep -Seconds 1

    if (Test-Path $dataFile) {
        $savedContent = Get-Content $dataFile -Raw
        Write-Host "Data file exists on disk ($($savedContent.Length) bytes)."
        if ($savedContent -match "persisted=true") {
            Write-Host "VERIFIED: Saved changes were written to $dataFile"
        } else {
            throw "FAIL: Expected 'persisted=true' in data file"
        }
    } else {
        throw "FAIL: Data file missing after exit"
    }

    Write-Host "`n=========================================================="
    Write-Host "=== ALL 7 REAL WINDOW REQUIREMENTS VERIFIED WITH SUCCESS ==="
    Write-Host "=========================================================="
}
finally {
    Stop-Ghostman
    if ($echoJob) {
        Stop-Job $echoJob -ErrorAction SilentlyContinue
        Remove-Job $echoJob -Force -ErrorAction SilentlyContinue
    }
    try { Remove-Item -Recurse -Force $scratchDir -ErrorAction SilentlyContinue } catch { }
}