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
    [string]$Configuration = 'Release',
    [int]$TimeoutSeconds = 120
)

$ErrorActionPreference = 'Stop'
$repo = Resolve-Path (Join-Path $PSScriptRoot '..')
$project = Join-Path $repo 'eng/uwp-probe/UwpProbe.csproj'
$packageName = 'ProGPU.UwpProbe'
$publisher = 'CN=ProGPUUwpProbeTest'
$artifacts = Join-Path $repo 'artifacts/uwp-probe'
New-Item -ItemType Directory -Force -Path $artifacts | Out-Null

function Step($message) { Write-Host "::group::$message" }
function EndStep { Write-Host '::endgroup::' }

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
    /p:AppxPackageSigningEnabled=true /p:NuGetAudit=false /bl:"$artifacts/msbuild.binlog"
if ($LASTEXITCODE -ne 0) { throw 'MSBuild packaging failed.' }
$msix = Get-ChildItem (Join-Path $repo 'eng/uwp-probe/AppPackages') -Recurse -Include *.msix, *.appx |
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
$deadline = (Get-Date).AddSeconds($TimeoutSeconds)
$result = $null
while ((Get-Date) -lt $deadline) {
    Start-Sleep -Seconds 2
    if (Test-Path $logPath) {
        $text = Get-Content $logPath -Raw -ErrorAction SilentlyContinue
        if ($text -match 'PROBE_RESULT: (OK|FAIL)') { $result = $Matches[1]; break }
    }
}
if (Test-Path $logPath) {
    Copy-Item $logPath (Join-Path $artifacts 'probe.log') -Force
    Write-Host (Get-Content $logPath -Raw)
}
else { Write-Host "No probe.log at $logPath" }
EndStep

Get-AppxPackage -Name $packageName | Remove-AppxPackage -ErrorAction SilentlyContinue
if ($result -ne 'OK') { throw "UWP probe did not report success (result: '$result')." }
Write-Host 'UWP probe presented Dawn frames to its CoreWindow.'
