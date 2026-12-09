<#
.SYNOPSIS
  Builds, signs, installs and runs eng/uwp-probe on Windows, and checks that it presented Dawn frames to its CoreWindow.

.DESCRIPTION
  The probe is a .NET 10 UWP app. dotnet build compiles it but cannot package it, so the MSIX comes from Visual Studio's
  MSBuild. The package is signed with a throw-away self-signed certificate that this script trusts machine-wide (it needs
  an elevated session, which GitHub-hosted runners provide). The app writes PROBE_RESULT to LocalState\probe.log.
#>
[CmdletBinding()]
param(
    # Uwp: eng/uwp-probe (CoreWindow). WinAppSdkPackaged / WinAppSdkUnpackaged: eng/winappsdk-probe (WinUI 3 window HWND).
    [ValidateSet('Uwp', 'WinAppSdkPackaged', 'WinAppSdkUnpackaged')]
    [string]$Mode = 'Uwp',
    [string]$Configuration = 'Release',
    [int]$TimeoutSeconds = 120
)

$ErrorActionPreference = 'Stop'
$repo = Resolve-Path (Join-Path $PSScriptRoot '..')
if ($Mode -eq 'Uwp') {
    $projectDir = Join-Path $repo 'eng/uwp-probe'
    $project = Join-Path $projectDir 'UwpProbe.csproj'
    $packageName = 'ProGPU.UwpProbe'
    $exeName = 'UwpProbe.exe'
}
else {
    $projectDir = Join-Path $repo 'eng/winappsdk-probe'
    $project = Join-Path $projectDir 'WinAppSdkProbe.csproj'
    $packageName = 'ProGPU.WinAppSdkProbe'
    $exeName = 'WinAppSdkProbe.exe'
}
$packaged = $Mode -ne 'WinAppSdkUnpackaged'
$publisher = 'CN=ProGPUUwpProbeTest'
$artifacts = Join-Path $repo "artifacts/probe-$Mode"
New-Item -ItemType Directory -Force -Path $artifacts | Out-Null

function Step($message) { Write-Host "::group::$message" }
function EndStep { Write-Host '::endgroup::' }

function Get-MagentaPixelCount([string]$path) {
    # Screenshot of the primary screen; counts pixels close to the probe's clear color (255, 0, 255).
    Add-Type -AssemblyName System.Windows.Forms, System.Drawing
    $bounds = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds
    $bitmap = New-Object System.Drawing.Bitmap $bounds.Width, $bounds.Height
    $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
    $graphics.CopyFromScreen($bounds.Location, [System.Drawing.Point]::Empty, $bounds.Size)
    $bitmap.Save($path, [System.Drawing.Imaging.ImageFormat]::Png)
    $count = 0
    $script:bluePixels = 0
    $script:cardBox = $null
    for ($y = 0; $y -lt $bitmap.Height; $y += 4) {
        for ($x = 0; $x -lt $bitmap.Width; $x += 4) {
            $c = $bitmap.GetPixel($x, $y)
            if ($c.R -gt 230 -and $c.G -lt 40 -and $c.B -gt 230) { $count++ }
            # The scene's card color (30, 64, 175).
            elseif ([math]::Abs($c.R - 30) -lt 12 -and [math]::Abs($c.G - 64) -lt 12 -and [math]::Abs($c.B - 175) -lt 12) {
                $script:bluePixels++
                if (-not $script:cardBox) { $script:cardBox = @($x, $y, $x, $y) }
                else {
                    if ($x -lt $script:cardBox[0]) { $script:cardBox[0] = $x }
                    if ($y -lt $script:cardBox[1]) { $script:cardBox[1] = $y }
                    if ($x -gt $script:cardBox[2]) { $script:cardBox[2] = $x }
                    if ($y -gt $script:cardBox[3]) { $script:cardBox[3] = $y }
                }
            }
        }
    }
    $graphics.Dispose(); $bitmap.Dispose()
    return $count
}

function Send-ProbeInput {
    # Click the middle of the scene's card and type a key, with the real mouse and keyboard.
    if (-not $script:cardBox) { Write-Host '::warning::No scene card was found on screen; no input injected.'; return }
    Add-Type -AssemblyName System.Windows.Forms
    Add-Type -Namespace Probe -Name Native -MemberDefinition @'
[System.Runtime.InteropServices.DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
[System.Runtime.InteropServices.DllImport("user32.dll")] public static extern void mouse_event(uint flags, uint dx, uint dy, uint data, System.UIntPtr extra);
'@
    $x = [int](($script:cardBox[0] + $script:cardBox[2]) / 2)
    $y = [int](($script:cardBox[1] + $script:cardBox[3]) / 2)
    Write-Host "Clicking the card at $x,$y and typing a key"
    [Probe.Native]::SetCursorPos($x, $y) | Out-Null
    Start-Sleep -Milliseconds 300
    [Probe.Native]::mouse_event(0x0002, 0, 0, 0, [System.UIntPtr]::Zero)
    Start-Sleep -Milliseconds 100
    [Probe.Native]::mouse_event(0x0004, 0, 0, 0, [System.UIntPtr]::Zero)
    Start-Sleep -Milliseconds 500
    [System.Windows.Forms.SendKeys]::SendWait('a')
}

function Wait-ForProbe([string]$logPath) {
    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    $script:result = $null
    $script:magentaPixels = -1
    $script:bluePixels = -1
    $shotTaken = $false
    while ((Get-Date) -lt $deadline) {
        Start-Sleep -Seconds 1
        if (Test-Path $logPath) {
            $text = Get-Content $logPath -Raw -ErrorAction SilentlyContinue
            # Frames are on screen from "Rendering loop started" for several seconds: look at the real desktop once.
            if (-not $shotTaken -and $text -match 'Scene steady') {
                $shotTaken = $true
                Start-Sleep -Seconds 2
                $script:magentaPixels = Get-MagentaPixelCount (Join-Path $artifacts 'screen.png')
                Write-Host "Magenta pixels on screen: $script:magentaPixels; scene card pixels: $script:bluePixels"
                Send-ProbeInput
            }
            if ($text -match 'PROBE_RESULT: (OK|FAIL)') { $script:result = $Matches[1]; break }
        }
    }
    if (Test-Path $logPath) {
        $copy = Join-Path $artifacts 'probe.log'
        if ($logPath -ne $copy) { Copy-Item $logPath $copy -Force }
        Write-Host (Get-Content $logPath -Raw)
    }
    else { Write-Host "No probe.log at $logPath" }
    return $script:result
}

function Finish($result) {
    if ($result -ne 'OK') { throw "Probe ($Mode) did not report success (result: '$result')." }
    # Informational: a headless runner may have no visible desktop, so an empty screenshot does not fail the job.
    if ($script:magentaPixels -le 0) { Write-Host "::warning::$Mode screenshot shows no probe-colored pixels ($script:magentaPixels)." }
    if ($script:bluePixels -le 0) { Write-Host "::warning::$Mode screenshot shows no scene card pixels." }
    $logText = Get-Content (Join-Path $artifacts 'probe.log') -Raw -ErrorAction SilentlyContinue
    foreach ($kind in 'pointer pressed', 'key down') {
        if ($logText -notmatch "INPUT $kind") { Write-Host "::warning::$Mode received no '$kind' input event." }
    }
    Write-Host "Probe ($Mode) presented Dawn frames (magenta pixels: $script:magentaPixels, card pixels: $script:bluePixels)."
}

if (-not $packaged) {
    Step 'Publish unpackaged (self-contained)'
    $publishDir = Join-Path $artifacts 'publish'
    & dotnet publish $project -c $Configuration -r win-x64 -p:Platform=x64 -p:WindowsPackageType=None -p:NuGetAudit=false -o $publishDir /bl:"$artifacts/dotnet.binlog"
    if ($LASTEXITCODE -ne 0) { throw 'dotnet publish failed.' }
    Write-Host "Published $((Get-ChildItem $publishDir -Recurse -File | Measure-Object Length -Sum).Sum / 1MB) MB"
    EndStep

    Step 'Run'
    $logPath = Join-Path $artifacts 'probe.log'
    $env:PROBE_LOG = $logPath
    Start-Process (Join-Path $publishDir $exeName) -WorkingDirectory $publishDir
    $result = Wait-ForProbe $logPath
    EndStep
    Finish $result
    return
}

Step 'Locate Visual Studio MSBuild'
$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
$msbuild = & $vswhere -latest -prerelease -requires Microsoft.Component.MSBuild -find 'MSBuild\**\Bin\MSBuild.exe' | Select-Object -First 1
if (-not $msbuild) { throw 'Visual Studio MSBuild.exe was not found.' }
Write-Host $msbuild
EndStep

Step 'Create and trust the test certificate'
$cert = New-SelfSignedCertificate -Type Custom -Subject $publisher -KeyUsage DigitalSignature `
    -FriendlyName 'ProGPU UWP probe test' -CertStoreLocation 'Cert:\CurrentUser\My' `
    -TextExtension @('2.5.29.37={text}1.3.6.1.5.5.7.3.3', '2.5.29.19={text}')
$cerPath = Join-Path $artifacts 'probe.cer'
Export-Certificate -Cert $cert -FilePath $cerPath | Out-Null
Import-Certificate -FilePath $cerPath -CertStoreLocation 'Cert:\LocalMachine\TrustedPeople' | Out-Null
Write-Host "Thumbprint $($cert.Thumbprint)"
EndStep

Step 'Restore and package'
# Packaging runs in the Publish target (a plain Build compiles only); /restore evaluates after the restore.
$env:MSBUILDDISABLENODEREUSE = '1'
& $msbuild $project /restore /t:Publish /nologo /v:minimal /nr:false "/p:Configuration=$Configuration" /p:Platform=x64 `
    /p:RuntimeIdentifier=win-x64 /p:GenerateAppxPackageOnBuild=true "/p:PackageCertificateThumbprint=$($cert.Thumbprint)" `
    /p:AppxPackageSigningEnabled=true /p:NuGetAudit=false $(if ($Mode -ne 'Uwp') { '/p:WindowsPackageType=MSIX' }) /bl:"$artifacts/msbuild.binlog"
if ($LASTEXITCODE -ne 0) { throw 'MSBuild packaging failed.' }
$msix = Get-ChildItem (Join-Path $projectDir 'AppPackages') -Recurse -Include *.msix, *.appx |
    Where-Object { $_.FullName -notmatch '\\Dependencies\\' } | Select-Object -First 1
if (-not $msix) { throw 'No MSIX/APPX was produced.' }
Write-Host "Package: $($msix.FullName) ($([math]::Round($msix.Length / 1MB, 1)) MB)"
EndStep

Step 'Install'
Add-AppxPackage -Path $msix.FullName
$package = Get-AppxPackage -Name $packageName
if (-not $package) { throw 'The package did not install.' }
Write-Host $package.PackageFamilyName
EndStep

Step 'Run'
$logPath = Join-Path $env:LOCALAPPDATA "Packages\$($package.PackageFamilyName)\LocalState\probe.log"
Start-Process "shell:AppsFolder\$($package.PackageFamilyName)!App"
$result = Wait-ForProbe $logPath
EndStep

Get-AppxPackage -Name $packageName | Remove-AppxPackage -ErrorAction SilentlyContinue
Finish $result
