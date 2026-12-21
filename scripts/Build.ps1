<#
.SYNOPSIS
    Builds gamestats, runs its self-test, and publishes it to the app folder.
.DESCRIPTION
    Publishes a framework-dependent build (needs the .NET 10 Desktop Runtime) to ..\app by
    default. The app keeps its data in a "data" folder next to the exe, so republishing never
    touches recorded history. Stop the running app first, or the copy fails.
.PARAMETER Output
    Where to publish. Default: the "app" folder at the repository root (never committed).
#>
param(
    [string]$Output = (Join-Path $PSScriptRoot '..\app')
)
$ErrorActionPreference = 'Stop'

# No usage data to Microsoft, no first-run HTTPS development certificate, no banner.
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
$env:DOTNET_NOLOGO = '1'

$project = Join-Path $PSScriptRoot '..\src\GameStats\GameStats.csproj'

if (Get-Process -Name gamestats -ErrorAction SilentlyContinue) {
    throw 'gamestats is running. Close it first (right-click its window or its tray icon and choose Quit), then build again.'
}

dotnet build $project -c Release
if ($LASTEXITCODE -ne 0) { throw 'Build failed.' }

$exe = Join-Path $PSScriptRoot '..\src\GameStats\bin\Release\net10.0-windows\gamestats.exe'
$result = & $exe --selftest | Out-String
Write-Host $result
if ($LASTEXITCODE -ne 0) { throw "Self-test failed ($LASTEXITCODE)." }

dotnet publish $project -c Release -o $Output --no-build
if ($LASTEXITCODE -ne 0) { throw 'Publish failed.' }
Write-Host "Published to $((Resolve-Path $Output).Path)"
