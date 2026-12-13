# Builds 5D III Remote for Windows (x64) into dist\5D III Remote, ready to copy to any PC.
#   .\build.ps1            build and run the automatic tests
#   .\build.ps1 -SkipTests build only
# Needs Rust with the x86_64-pc-windows-msvc target, Visual Studio's C++ build tools and the .NET 10 SDK.
param([switch]$SkipTests)
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot

function Invoke-Step([string]$name, [scriptblock]$step) {
    Write-Host "== $name"
    & $step
    if ($LASTEXITCODE -ne 0) { throw "$name failed." }
}

foreach ($tool in 'cargo', 'dotnet') {
    if (-not (Get-Command $tool -ErrorAction SilentlyContinue)) { throw "$tool is not installed or not on PATH." }
}

# cargo reads .cargo\config.toml only from the folder it runs in.
Push-Location bridge
try { Invoke-Step 'Camera library' { cargo build --release --locked } } finally { Pop-Location }

if (-not $SkipTests) {
    Invoke-Step 'Build tests' { dotnet build tests -c Release -v q }
    Invoke-Step 'Run tests' { & '.\tests\bin\Release\net10.0-windows\win-x64\FiveDIIIRemote.Tests.exe' }
}

$out = Join-Path $PSScriptRoot 'dist\5D III Remote'
if (Test-Path $out) { Remove-Item $out -Recurse -Force }
Invoke-Step 'App' { dotnet publish src\App -c Release -v q -o $out -p:DebugType=none }
Copy-Item THIRD-PARTY-NOTICES.txt, README.md $out

$zip = Join-Path $PSScriptRoot 'dist\5D-III-Remote-windows-x64.zip'
if (Test-Path $zip) { Remove-Item $zip }
Add-Type -AssemblyName System.IO.Compression.FileSystem
[IO.Compression.ZipFile]::CreateFromDirectory($out, $zip, 'Optimal', $true)
Write-Host "Done: $out\5D III Remote.exe"
Write-Host "      $zip ($([math]::Round((Get-Item $zip).Length / 1MB)) MB)"
