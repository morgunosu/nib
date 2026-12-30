param([switch]$NoTest, [switch]$Stress)
$ErrorActionPreference = 'Stop'
$originalFlags = $env:CARGO_ENCODED_RUSTFLAGS
Push-Location $PSScriptRoot
try {
    if (-not (Get-Command cargo -ErrorAction SilentlyContinue)) {
        $local = Join-Path $PSScriptRoot '..\..\audit\three'
        if (Test-Path -LiteralPath "$local\cargo\bin\cargo.exe") {
            $env:CARGO_HOME = (Resolve-Path -LiteralPath "$local\cargo").Path
            $env:RUSTUP_HOME = (Resolve-Path -LiteralPath "$local\rust").Path
            $env:PATH = "$env:CARGO_HOME\bin;$env:PATH"
        } else { throw 'Install Rust with rustup and add the x86_64-pc-windows-gnu target' }
    }
    if (-not (Get-Command windres -ErrorAction SilentlyContinue)) {
        $found = Get-ChildItem "$env:LOCALAPPDATA\Microsoft\WinGet\Packages" -Recurse -Filter windres.exe -ErrorAction SilentlyContinue | Select-Object -First 1
        if (-not $found) { throw 'windres missing. Install WinLibs POSIX UCRT.' }
        $env:PATH = "$($found.DirectoryName);$env:PATH"
    }
    # Rust includes paths from dependencies in panic locations, even after
    # stripping debug info. Cargo's separator keeps paths with spaces intact.
    $flags = @()
    if ($originalFlags) { $flags += $originalFlags -split [char]31 }
    elseif ($env:RUSTFLAGS) { $flags += $env:RUSTFLAGS.Trim() -split '\s+' }
    $cargoHome = if ($env:CARGO_HOME) { $env:CARGO_HOME } else { Join-Path $HOME '.cargo' }
    $sysroot = rustc --print sysroot
    if ($LASTEXITCODE) { throw 'Cannot locate Rust toolchain' }
    $flags += "--remap-path-prefix=$HOME=/home"
    $flags += "--remap-path-prefix=$PSScriptRoot=/nib/core"
    $flags += "--remap-path-prefix=$cargoHome=/cargo"
    $flags += "--remap-path-prefix=$sysroot=/rust"
    $env:CARGO_ENCODED_RUSTFLAGS = $flags -join [char]31
    $target = 'x86_64-pc-windows-gnu'
    $options = @('--release','--locked','--target',$target,'--target-dir','target')
    cargo build @options --bins
    if ($LASTEXITCODE) { throw 'Rust build failed' }
    if (-not $NoTest) {
        cargo test @options
        if ($LASTEXITCODE) { throw 'Rust regression failed' }
        if ($Stress) {
            cargo test @options --lib -- --ignored --exact regression::stress_reports
            if ($LASTEXITCODE) { throw 'Rust report stress test failed' }
        }
    }
    New-Item -ItemType Directory -Path build -Force | Out-Null
    foreach ($name in 'nib-core','nibtest','ipctest') {
        Copy-Item -LiteralPath "target\$target\release\$name.exe" -Destination "build\$name.exe" -Force
    }
} finally {
    $env:CARGO_ENCODED_RUSTFLAGS = $originalFlags
    Pop-Location
}
