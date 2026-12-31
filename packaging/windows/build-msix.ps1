#Requires -Version 7.4
<#
.SYNOPSIS
Builds the Microsoft Store package from a self-contained publish folder (ADR 0097).
.DESCRIPTION
Needs makepri and makeappx from the Windows SDK. Without the Store identity it builds a test package that an administrator
can install on Windows 11 with: Add-AppxPackage -AllowUnsigned -Path <file>
.EXAMPLE
./build-msix.ps1 -Version 1.3.0 -Rid win-x64 -PublishDir artifacts/publish-win-x64 -OutputDir artifacts/store
#>
param(
    # The Store refuses a leading 0 and keeps the fourth part for itself.
    [Parameter(Mandatory)][ValidatePattern('^[1-9]\d*\.\d+\.\d+$')][string]$Version,
    [Parameter(Mandatory)][ValidateSet('win-x64', 'win-arm64')][string]$Rid,
    [Parameter(Mandatory)][string]$PublishDir,
    [Parameter(Mandatory)][string]$OutputDir,
    [string]$IdentityName = 'Ghostman.Test',
    # This OID marks a package as unsigned on purpose; Windows installs no other unsigned package.
    [string]$Publisher = 'CN=Ghostman Test, OID.2.25.311729368913984317654407730594956997722=1',
    [string]$PublisherDisplayName = 'Ghostman (test build)',
    # Folder with makepri.exe and makeappx.exe; the newest installed Windows SDK by default.
    [string]$SdkBin
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true

if (-not (Test-Path "$PublishDir/Ghostman.Desktop.exe")) { throw "No Ghostman.Desktop.exe in $PublishDir. Publish first." }
if (-not $SdkBin) {
    $SdkBin = Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\bin\10.*\x64\makeappx.exe" -ErrorAction Ignore |
        Sort-Object { [version]$_.Directory.Parent.Name } | Select-Object -Last 1 -ExpandProperty DirectoryName
    if (-not $SdkBin) { throw 'The Windows SDK (makeappx.exe) is not installed. Install it or pass -SdkBin.' }
}

$work = Join-Path ([IO.Path]::GetTempPath()) "ghostman-msix-$([Guid]::NewGuid().ToString('N'))"
$stage = Join-Path $work 'package'
$assets = Join-Path $stage 'Assets'
New-Item -ItemType Directory -Force $assets, $OutputDir | Out-Null
try {
    $manifest = Get-Content "$PSScriptRoot/AppxManifest.xml" -Raw
    $values = @{
        IDENTITY_NAME          = $IdentityName
        PUBLISHER              = $Publisher
        PUBLISHER_DISPLAY_NAME = $PublisherDisplayName
        VERSION                = "$Version.0"
        ARCHITECTURE           = $Rid -replace '^win-'
    }
    foreach ($key in $values.Keys) { $manifest = $manifest.Replace("{{$key}}", [Security.SecurityElement]::Escape($values[$key])) }
    Set-Content "$stage/AppxManifest.xml" $manifest

    Add-Type -AssemblyName System.Drawing.Common
    $ico = (Resolve-Path "$PSScriptRoot/../../src/Ghostman.Desktop/Assets/Ghostman.ico").Path
    $iconSizes = 16, 24, 32, 48, 256
    function Save-Logo([int]$size, [string]$name) {
        # The icon's own drawing at this size when it has one, else the largest one scaled down.
        $from = $size -in $iconSizes ? $size : 256
        $icon = [Drawing.Icon]::new($ico, $from, $from)
        $source = $icon.ToBitmap()
        $target = [Drawing.Bitmap]::new($size, $size)
        $canvas = [Drawing.Graphics]::FromImage($target)
        $canvas.InterpolationMode = 'HighQualityBicubic'
        $canvas.PixelOffsetMode = 'HighQuality'
        $canvas.DrawImage($source, 0, 0, $size, $size)
        $target.Save((Join-Path $assets $name), [Drawing.Imaging.ImageFormat]::Png)
        $canvas, $target, $source, $icon | ForEach-Object Dispose
    }
    Save-Logo 50 'StoreLogo.png'
    Save-Logo 150 'Square150x150Logo.png'
    Save-Logo 44 'Square44x44Logo.png'
    # "Unplated" icons keep Windows from drawing a coloured square behind the icon in the taskbar.
    foreach ($size in $iconSizes) {
        foreach ($form in '', '_altform-unplated', '_altform-lightunplated') { Save-Logo $size "Square44x44Logo.targetsize-$size$form.png" }
    }

    # Indexed before the app is copied in, so only the logos are treated as resources.
    & "$SdkBin/makepri.exe" createconfig /cf "$work/priconfig.xml" /dq en-US /o | Out-Null
    & "$SdkBin/makepri.exe" new /pr $stage /cf "$work/priconfig.xml" /mn "$stage/AppxManifest.xml" /of "$stage/resources.pri" /o | Out-Null

    Copy-Item "$PublishDir/*" $stage -Recurse
    $package = Join-Path $OutputDir "Ghostman-$Version-$Rid.msix"
    & "$SdkBin/makeappx.exe" pack /o /d $stage /p $package | Out-Null
    Write-Host "Created $package"
}
finally {
    Remove-Item $work -Recurse -Force -ErrorAction Ignore
}
