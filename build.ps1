$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
$gpp = Get-Command g++ -ErrorAction SilentlyContinue
if (-not $gpp) {
    $found = Get-ChildItem "$env:LOCALAPPDATA\Microsoft\WinGet\Packages" -Recurse -Filter g++.exe -ErrorAction SilentlyContinue | Select-Object -First 1
    if (-not $found) { throw 'g++ not found: winget install BrechtSanders.WinLibs.POSIX.UCRT' }
    $env:PATH = "$($found.DirectoryName);$env:PATH"
}

mingw32-make -C core -j8
if ($LASTEXITCODE) { throw 'core build failed' }
if (-not (Test-Path core/build/nib-core.exe)) { throw 'core/build/nib-core.exe missing' }


& ".\core\build\resampletest.exe"
if ($LASTEXITCODE) { throw 'resample tests failed' }
$stage = Join-Path $PSScriptRoot 'dist\nib'
dotnet publish ui/Nib.csproj -c Release -r win-x64 -o $stage
if ($LASTEXITCODE) { throw 'ui publish failed' }
Copy-Item README.txt, README-quiet.txt, LICENSE, THIRD-PARTY.txt $stage -Force
