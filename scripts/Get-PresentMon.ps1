<#
.SYNOPSIS
    Downloads Intel's PresentMon console tool (the pinned version) for gamestats' frame rate, and
    checks it before installing it.
.DESCRIPTION
    - Downloads PresentMon-<version>-x64.exe from the official GameTechDev/PresentMon GitHub release
      into a new, empty temporary folder.
    - Checks its SHA-256 against the value pinned here (and in FrameCapture.cs), and that it carries
      a valid Authenticode signature from Intel Corporation.
    - Only then copies it into the app's tools folder. Nothing is run.
    gamestats checks the SHA-256 again before every run. To move to a new PresentMon version, update
    the version and hash here and in src\GameStats\FrameCapture.cs together, from the release page.
.PARAMETER Destination
    Where to install it. Default: the "tools" folder of the published app (..\app\tools).
#>
param(
    [string]$Destination = (Join-Path $PSScriptRoot '..\app\tools')
)
$ErrorActionPreference = 'Stop'

$Version = '2.6.1'
$File = "PresentMon-$Version-x64.exe"
$Url = "https://github.com/GameTechDev/PresentMon/releases/download/v$Version/$File"
$Sha256 = '809c339627136cb618b1c702a330045614d90bed42a9a4c74f0d817d8142845a'

[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
$work = Join-Path ([IO.Path]::GetTempPath()) ("gamestats-presentmon-" + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $work | Out-Null
try {
    $download = Join-Path $work $File
    Write-Host "Downloading $Url"
    Invoke-WebRequest -Uri $Url -OutFile $download -UseBasicParsing

    $actual = (Get-FileHash -Path $download -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($actual -ne $Sha256) { throw "SHA-256 mismatch: expected $Sha256, got $actual. Not installed." }
    Write-Host "SHA-256 matches the pinned value."

    $sig = Get-AuthenticodeSignature -FilePath $download
    if ($sig.Status -ne 'Valid') { throw "Signature is not valid ($($sig.Status)). Not installed." }
    if ($sig.SignerCertificate.Subject -notmatch 'O=Intel Corporation') {
        throw "Signed by an unexpected publisher: $($sig.SignerCertificate.Subject). Not installed."
    }
    Write-Host "Signed by: $($sig.SignerCertificate.Subject)"

    New-Item -ItemType Directory -Path $Destination -Force | Out-Null
    Copy-Item -Path $download -Destination (Join-Path $Destination $File) -Force
    Write-Host "Installed to $((Resolve-Path $Destination).Path)\$File"
}
finally {
    Remove-Item -Path $work -Recurse -Force -ErrorAction SilentlyContinue
}
