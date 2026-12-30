# nib build: Rust core (Cargo), the differential tests, then the avalonia ui with the core inside it.
#   .\build.ps1                 build + test + publish to ..\dist\nib  (one nib.exe, the core rides inside it)
#   .\build.ps1 -NoTest         skip the differential tests
#   .\build.ps1 -Install <dir>  also copy the finished app into <dir> (closes a nib running from there first)
#   -Package includes corresponding source, dependency notices and hashes in dist/nib.zip
#   -SignThumbprint <thumbprint> -TimestampUrl <RFC3161 URL> signs the embedded core and the finished application
param([switch]$NoTest, [string]$Install, [switch]$Package,
      [ValidatePattern('^[a-fA-F0-9]{40}$')][string]$SignThumbprint, [string]$TimestampUrl)
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
if ($Package -and $NoTest) { throw 'Release packages require tests. Use -NoTest only for a development build.' }
if ($SignThumbprint) {
    if ($TimestampUrl -notmatch '^https?://') { throw 'Signing requires -TimestampUrl with an RFC3161 timestamp service' }
    $signTool = (Get-Command signtool.exe -ErrorAction Stop).Source
    $cert = Get-Item -LiteralPath "Cert:\CurrentUser\My\$SignThumbprint"
    if (-not $cert.HasPrivateKey -or $cert.NotAfter -le (Get-Date) -or $cert.NotBefore -gt (Get-Date)) {
        throw 'No valid signing certificate with a private key'
    }
} elseif ($TimestampUrl) { throw 'Specify -SignThumbprint when requesting a timestamp' }

function Add-NibSignature([string]$Binary) {
    & $signTool sign /sha1 $SignThumbprint /fd SHA256 /tr $TimestampUrl /td SHA256 $Binary
    if ($LASTEXITCODE) { throw "Signing failed for $Binary" }
    & $signTool verify /pa /all /tw $Binary
    if ($LASTEXITCODE) { throw "Signature verification failed for $Binary" }
}

python tools/mklogo.py
if ($LASTEXITCODE) { throw 'logo build failed' }
& "$PSScriptRoot/core/build.ps1" -NoTest:$NoTest -Stress:$Package
if ($LASTEXITCODE) { throw 'core build failed' }
if (-not (Test-Path core/build/nib-core.exe)) { throw 'core/build/nib-core.exe missing' }

if (-not $NoTest) {
    python tools/test_reference.py
    if ($LASTEXITCODE) { throw 'could not restore the differential test reference' }
    dotnet build tests/DiffTest -c Release -m:1
    if ($LASTEXITCODE) { throw 'could not build differential tests' }
    dotnet run -c Release --no-build --project tests/DiffTest -- (Resolve-Path core/build/nibtest.exe)
    if ($LASTEXITCODE) { throw 'differential tests failed' }
}

$dist = Join-Path $PSScriptRoot '..\dist\nib'
$stage = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\dist\nib.staging'))
if (Test-Path -LiteralPath $stage) {
    $existing = Get-Item -LiteralPath $stage -Force
    if ($existing.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint) -or $existing.FullName -ne $stage) {
        throw 'Unexpected staging directory'
    }
    Remove-Item -LiteralPath $stage -Recurse -Force
}
# the publish embeds core/build/nib-core.exe into nib.exe (ui/Nib.csproj)
$coreBinary = (Resolve-Path -LiteralPath 'core/build/nib-core.exe').Path
if ($SignThumbprint) {
    # Sign a copy so a later unsigned build cannot silently reuse a previous signature.
    $signedDir = New-Item -ItemType Directory -Force -Path 'core/build/signed'
    $coreBinary = Join-Path $signedDir.FullName 'nib-core.exe'
    Copy-Item -LiteralPath 'core/build/nib-core.exe' -Destination $coreBinary -Force
    Add-NibSignature $coreBinary
}
# Regenerate the bundled runtime config even when cached outputs have valid timestamps.
dotnet clean ui/Nib.csproj -c Release -r win-x64 -v:q
if ($LASTEXITCODE) { throw 'ui clean failed' }
dotnet publish ui/Nib.csproj -c Release -r win-x64 -o $stage "-p:CoreBinary=$coreBinary"
if ($LASTEXITCODE) { throw 'ui publish failed' }
$config = Get-Content -LiteralPath 'ui/bin/Release/net10.0/win-x64/nib.runtimeconfig.json' -Raw | ConvertFrom-Json
if ($config.runtimeOptions.tfm -ne 'net10.0') { throw 'Invalid UI runtime config' }
if ($SignThumbprint) { Add-NibSignature (Join-Path $stage 'nib.exe') }
else { Write-Host 'Unsigned build. No code signing certificate selected.' }
Copy-Item README.txt, README-quiet.txt, LICENSE $stage -Force
Remove-Item "$stage\*.pdb" -ErrorAction SilentlyContinue  # native debug symbols from the skia/harfbuzz packages
if ($Package) {
    $expected = ([xml](Get-Content ui/Nib.csproj -Raw)).SelectSingleNode('//Version').InnerText
    # PE numeric versions omit the prerelease suffix. ProductVersion keeps it.
    $numeric = ($expected -split '-', 2)[0]
    foreach ($binary in @($coreBinary, (Join-Path $stage 'nib.exe'))) {
        $info = (Get-Item -LiteralPath $binary).VersionInfo
        $actual = "$($info.FileMajorPart).$($info.FileMinorPart).$($info.FileBuildPart)"
        if ($actual -ne $numeric -or ($info.ProductVersion -split ' ', 2)[0] -ne $expected) {
            throw "Version mismatch in $binary ($actual, $($info.ProductVersion) vs $expected)"
        }
    }
    python tools/smoke.py (Join-Path $stage 'nib.exe')
    if ($LASTEXITCODE) { throw 'Offline UI checks failed' }
    python tools/package.py $stage $coreBinary
    if ($LASTEXITCODE) { throw 'release packaging failed' }
}
# into dist: a nib started from there keeps its exe locked. a running exe can be renamed, not replaced: it moves
# aside as *.old (it keeps running, the next start is the new one) and a later build clears it
New-Item -ItemType Directory -Force $dist | Out-Null
Get-ChildItem $dist -Filter '*.old' | Remove-Item -Force -ErrorAction SilentlyContinue
$managed = @('nib.exe','README.txt','README-quiet.txt','LICENSE','nib-source.zip','THIRD-PARTY.txt','SHA256SUMS.txt')
Get-ChildItem $dist -File | Where-Object { $_.Name -in $managed } | ForEach-Object {
    $file = $_.FullName  # inside catch, $_ is the error
    try { Remove-Item $file -Force -ErrorAction Stop }
    catch { Move-Item $file "$file.$(Get-Date -Format yyyyMMdd-HHmmss).old" -Force }
}
Get-ChildItem $stage | Move-Item -Destination $dist -Force
Remove-Item $stage -Recurse -Force
Write-Host "done: $((Resolve-Path $dist).Path)"

function Stop-InstalledNib([string]$file) {
    $expected = Join-Path $target $file
    $sid = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
    foreach ($proc in Get-Process -Name ([IO.Path]::GetFileNameWithoutExtension($file)) -ErrorAction SilentlyContinue) {
        try {
            $null = $proc.Handle
            if ($proc.Path -ne $expected -or $proc.SessionId -ne [Diagnostics.Process]::GetCurrentProcess().SessionId) { continue }
            $info = Get-CimInstance Win32_Process -Filter "ProcessId=$($proc.Id)"
            if ($info -and (Invoke-CimMethod -InputObject $info -MethodName GetOwnerSid).Sid -eq $sid -and !$proc.HasExited) {
                $proc.Kill()
                if (!$proc.WaitForExit(3000)) { throw "Cannot stop $expected" }
            }
        } finally { $proc.Dispose() }
    }
}

if ($Install) {
    New-Item -ItemType Directory -Force $Install | Out-Null
    $target = (Resolve-Path $Install).Path
    # a nib running from there locks nib.exe: close it (the core keeps the pen; the new nib swaps the core if it changed)
    Stop-InstalledNib 'nib.exe'
    # nib 0.1 / 0.2 kept their core as nibd.exe in the same folder
    if (Test-Path -LiteralPath "$target\nibd.exe") {
        Stop-InstalledNib 'nibd.exe'
        Remove-Item -LiteralPath "$target\nibd.exe" -Force
    }
    Start-Sleep -Milliseconds 300
    Copy-Item "$dist\*" $target -Recurse -Force -Exclude '*.old'
    Remove-Item "$target\*.pdb" -ErrorAction SilentlyContinue
    Write-Host "installed: $target"
}
