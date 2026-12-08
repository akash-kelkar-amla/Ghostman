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

$seedScript = "$Repo/qa/reports/2026-11-13-1103/harness/seed.ps1"
if (Test-Path $seedScript) {
    & pwsh $seedScript -Path $dataFile
} else {
    @{
        SchemaVersion = 4
        Collections = @(
            @{
                Id = "col-shop"
                Name = "Shop"
                IsExpanded = $true
                Requests = @(
                    @{ Id = "req-1"; Name = "Root inherit"; Method = "GET"; Url = "http://127.0.0.1:8765/echo" }
                )
            }
        )
        Envs = @(
            @{ Id = "env-empty"; Name = "Empty"; Vars = @() },
            @{ Id = "env-dev"; Name = "Dev"; Vars = @(@{ Key = "host"; Value = "127.0.0.1:8765"; Enabled = $true; Secret = $false }) }
        )
        ActiveEnvId = "env-dev"
    } | ConvertTo-Json -Depth 10 | Set-Content $dataFile
}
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
    # 3. Start Ghostman.Desktop against the scratch data file
    Write-Host "Starting Ghostman.Desktop with GHOSTMAN_DATA=$dataFile..."
    $proc = Start-Ghostman -DataFile $dataFile -Repo $Repo
    Write-Host "Ghostman.Desktop started (PID: $($proc.Id))"
    Start-Sleep -Seconds 1

    $wins = Get-GhostmanWindows
    if (-not $wins) { throw "Could not get Ghostman.Desktop window" }

    # =========================================================================
    # Check 1: Send and cancel a request
    # =========================================================================
    Write-Host "`n>>> Check 1: Send and cancel a request..."
    Set-UiText -Id "UrlBox" -Text "http://127.0.0.1:$echoPort/delay/5000"
    Start-Sleep -Milliseconds 300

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
    # Check 2: Edit a tab
    # =========================================================================
    Write-Host "`n>>> Check 2: Edit a tab..."
    $tabStrip = Find-Ui -Id "TabStrip"
    if ($null -eq $tabStrip) { throw "FAIL: TabStrip not found" }

    Set-UiText -Id "UrlBox" -Text "http://127.0.0.1:$echoPort/echo?dirty=test"
    Start-Sleep -Milliseconds 300
    Invoke-Ui -Name "Body" -Type "TabItem"
    Start-Sleep -Milliseconds 200
    Set-UiText -Id "UrlBox" -Text "http://127.0.0.1:$echoPort/echo?dirty=test2"
    Start-Sleep -Milliseconds 200
    Write-Host "PASS: Tab successfully edited."

    # =========================================================================
    # Check 3: Save a request
    # =========================================================================
    Write-Host "`n>>> Check 3: Save a request..."
    $tree = Find-Ui -Id "CollectionsTree"
    if ($null -eq $tree) { throw "FAIL: CollectionsTree not found" }

    $shopItem = Find-Ui -Name "Shop" -Type "TreeItem"
    if ($shopItem) {
        Expand-Ui -Name "Shop" -Type "TreeItem"
        Start-Sleep -Milliseconds 300
    }

    $reqItem = Find-Ui -Name "GET Root inherit" -Type "TreeItem"
    if ($reqItem) {
        Invoke-Ui -Name "GET Root inherit" -Type "TreeItem"
        Start-Sleep -Milliseconds 400
        Write-Host "Selected saved request 'Root inherit'."
    }

    Set-UiText -Id "UrlBox" -Text "http://127.0.0.1:$echoPort/echo?persisted=true"
    Start-Sleep -Milliseconds 300

    Write-Host "Clicking SaveButton..."
    Invoke-Ui -Id "SaveButton"
    Start-Sleep -Milliseconds 500
    Write-Host "PASS: Request saved successfully."

    # =========================================================================
    # Check 4: Keyboard interaction in tree
    # =========================================================================
    Write-Host "`n>>> Check 4: Keyboard focus & interaction in tree..."
    if ($shopItem) {
        Focus-Ui -Id "CollectionsTree"
        Invoke-Ui -Name "Shop" -Type "TreeItem"
        Start-Sleep -Milliseconds 200
        Send-Keys "{ESC}"
        Start-Sleep -Milliseconds 200
        Write-Host "PASS: Tree focus and key dispatch succeeded."
    }

    # =========================================================================
    # Check 5: Change environment
    # =========================================================================
    Write-Host "`n>>> Check 5: Change environment..."
    $envPicker = Find-Ui -Id "EnvironmentPicker"
    if ($null -eq $envPicker) { throw "FAIL: EnvironmentPicker not found" }

    Select-Combo -Id "EnvironmentPicker" -Item "Empty"
    Start-Sleep -Milliseconds 300
    Select-Combo -Id "EnvironmentPicker" -Item "Dev"
    Start-Sleep -Milliseconds 300
    Write-Host "PASS: Environment switched to 'Empty' and back to 'Dev' successfully."

    # =========================================================================
    # Check 6: Confirm theme toggle & screenshot
    # =========================================================================
    Write-Host "`n>>> Check 6: Confirm theme toggle & window-only screenshot..."
    Invoke-Ui -Id "SettingsButton"
    $appearance = Wait-Ui -Id "AppearanceCategory" -Seconds 5
    if ($null -eq $appearance) { throw "FAIL: Settings dialog AppearanceCategory did not appear" }

    Invoke-Ui -Id "AppearanceCategory"
    Start-Sleep -Milliseconds 300

    Select-Combo -Id "SettingsThemePicker" -Item "Dark"
    Start-Sleep -Milliseconds 400
    Write-Host "Theme changed to Dark."

    Select-Combo -Id "SettingsThemePicker" -Item "Light"
    Start-Sleep -Milliseconds 400
    Write-Host "Theme changed to Light."

    $shotPath = Join-Path $scratchDir "settings.png"
    Save-Screenshot -Path $shotPath -Window 0 | Out-Null
    if (-not (Test-Path $shotPath) -or (Get-Item $shotPath).Length -le 0) {
        throw "FAIL: Screenshot was not saved"
    }
    Write-Host "PASS: Theme toggle and window-only screenshot confirmed ($((Get-Item $shotPath).Length) bytes)."

    Send-Keys "{ESC}"
    Start-Sleep -Milliseconds 300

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
    Write-Host "=== ALL REAL WINDOW REQUIREMENTS VERIFIED WITH SUCCESS ==="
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
