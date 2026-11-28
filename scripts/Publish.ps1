<#
.SYNOPSIS
  Builds a self-contained, ready-to-share folder (and zip) in dist\.
.DESCRIPTION
  Friends just unzip and run LilacInstances.exe; no .NET install needed.
  The three executables must sit in the same folder with native\termwrap next to them.
#>
param(
    [string]$Configuration = 'Release',
    [switch]$NoZip
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$out = Join-Path $root 'dist\LilacInstances'
if (Test-Path $out) { Remove-Item $out -Recurse -Force }

$projects = @(
    'src\LilacInstances.App\LilacInstances.App.csproj',
    'src\LilacInstances.Setup\LilacInstances.Setup.csproj',
    'src\LilacInstances.Cli\LilacInstances.Cli.csproj'
)
foreach ($project in $projects) {
    dotnet publish (Join-Path $root $project) -c $Configuration -r win-x64 --self-contained true -o $out -p:DebugType=embedded -nologo -v q
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed for $project" }
}

$payload = Join-Path $out 'native\termwrap\v0.6'
if (-not (Test-Path (Join-Path $payload 'x64\TermWrap.dll'))) {
    Copy-Item (Join-Path $root 'third_party\termwrap\v0.6') $payload -Recurse -Force
}

foreach ($required in 'LilacInstances.exe', 'LilacInstances.Setup.exe', 'lilac-instances.exe', 'native\termwrap\v0.6\payload.json') {
    if (-not (Test-Path (Join-Path $out $required))) { throw "Publish output is missing $required" }
}

if (-not $NoZip) {
    $zip = Join-Path $root 'dist\LilacInstances-win-x64.zip'
    if (Test-Path $zip) { Remove-Item $zip -Force }
    Compress-Archive -Path $out -DestinationPath $zip
    Write-Host "Zip: $zip"
}
Write-Host "Folder: $out"
