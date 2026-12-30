# Builds the mod and makes build\OpenDispatcher-<version>.zip, ready for Unity Mod Manager.
param([string]$DotNet = 'dotnet', [string]$Browser = '', [switch]$SkipTests)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$version = (Get-Content "$root\info.json" -Raw | ConvertFrom-Json).Version

& $DotNet build "$root\OpenDispatcher\OpenDispatcher.csproj" -c Release -v q "-p:Version=$version"
if ($LASTEXITCODE) { throw 'The build failed.' }

if (-not $SkipTests) {
    & $DotNet build "$root\Tests\PretendGame\PretendGame.csproj" -c Release -v q
    if ($LASTEXITCODE) { throw 'The test build failed.' }
    node "$root\Tests\run-tests.mjs" "$root\Tests\PretendGame\bin\Release\net8.0\PretendGame.dll" $DotNet $Browser
    if ($LASTEXITCODE) { throw 'A test failed.' }
}

$folder = "$root\build\OpenDispatcher"
New-Item -ItemType Directory -Force $folder | Out-Null
Copy-Item "$root\OpenDispatcher\bin\Release\netstandard2.0\OpenDispatcher.dll", "$root\info.json", "$root\LICENSE", "$root\CREDITS.md", "$root\README.md" $folder -Force
Compress-Archive $folder "$root\build\OpenDispatcher-$version.zip" -Force
Get-FileHash "$root\build\OpenDispatcher-$version.zip" -Algorithm SHA256 | Format-List Hash, Path
