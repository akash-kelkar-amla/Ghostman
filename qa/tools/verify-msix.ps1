#Requires -Version 7.4
<#
.SYNOPSIS
Installs a test Store package, opens it with data left by the installer version, and uninstalls it (ADR 0097).
.DESCRIPTION
Proves that the package keeps the data in the real %APPDATA%\Ghostman: existing data opens and is saved there, nothing is
redirected to the package's private folder, and uninstalling leaves it. Needs an administrator and Windows 11 / Server 2025,
and refuses to run where Ghostman already has data. Meant for CI (cross-platform-qa.yml) or a clean virtual machine.
#>
param([Parameter(Mandatory)][string]$Package)

$ErrorActionPreference = 'Stop'

$data = Join-Path $env:APPDATA 'Ghostman'
if (Test-Path $data) { throw "$data exists. This check writes there, so run it on a machine without Ghostman data." }

function Assert([bool]$ok, [string]$what) {
    if (-not $ok) { throw "FAILED: $what" }
    Write-Host "ok: $what"
}
function Wait-For([scriptblock]$condition, [string]$what, [int]$seconds = 40) {
    $until = (Get-Date).AddSeconds($seconds)
    while (-not (& $condition)) {
        if ((Get-Date) -gt $until) { throw "FAILED: no $what within $seconds s" }
        Start-Sleep -Milliseconds 250
    }
    Write-Host "ok: $what"
}

# Data as an older installed Ghostman left it: opening it upgrades the file, which proves the app wrote to this copy.
New-Item -ItemType Directory $data | Out-Null
$file = Join-Path $data 'data.json'
'{"SchemaVersion":4,"Collections":[{"Id":"col-shop","Name":"Shop","Requests":[]}],"Envs":[]}' | Set-Content $file

Add-AppxPackage -Path $Package -AllowUnsigned
$installed = Get-AppxPackage -Name 'Ghostman.Test'
try {
    Assert ($null -ne $installed) 'the package is installed'
    Assert (Test-Path "$($installed.InstallLocation)\AppxManifest.xml") 'the manifest that turns off the update check is next to the exe'

    Start-Process "shell:AppsFolder\$($installed.PackageFamilyName)!Ghostman"
    Wait-For { (Get-Process Ghostman.Desktop -ErrorAction Ignore).MainWindowHandle } 'Ghostman window'
    $process = Get-Process Ghostman.Desktop
    Assert ((tasklist /apps /fo csv | Out-String) -match 'Ghostman\.Desktop\.exe.*Ghostman\.Test') 'it runs with the package identity'

    Start-Sleep -Seconds 3 # let the first frame draw
    Add-Type -AssemblyName System.Windows.Forms, System.Drawing.Common
    $screen = [Windows.Forms.Screen]::PrimaryScreen.Bounds
    $shot = [Drawing.Bitmap]::new($screen.Width, $screen.Height)
    [Drawing.Graphics]::FromImage($shot).CopyFromScreen(0, 0, 0, 0, $shot.Size)
    $shot.Save((Join-Path (Split-Path (Resolve-Path $Package)) 'store-package.png'))

    $process.CloseMainWindow() | Out-Null
    Wait-For { $process.HasExited } 'normal exit'

    $saved = Get-Content $file -Raw | ConvertFrom-Json
    Assert ($saved.SchemaVersion -gt 4 -and $saved.Collections[0].Name -eq 'Shop') 'existing data was opened and saved in the real folder'
    $private = "$env:LOCALAPPDATA\Packages\$($installed.PackageFamilyName)\LocalCache\Roaming\Ghostman"
    Assert (-not (Test-Path $private)) 'nothing was redirected to the private folder'
}
finally {
    Get-Process Ghostman.Desktop -ErrorAction Ignore | Stop-Process -Force
    Get-AppxPackage -Name 'Ghostman.Test' | Remove-AppxPackage
}
Assert (Test-Path $file) 'uninstalling left the data'
