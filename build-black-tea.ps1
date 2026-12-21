# Windows x64, Rust MSVC + Windows SDK DXC and .NET 8 Desktop SDK.
[CmdletBinding()]
param(
    [string]$Destination = (Join-Path $PSScriptRoot 'dist\BLACK-TEA-Win64'),
    [switch]$SkipCoreBuild,
    [string]$ReferenceArchive,
    [string]$VendorRoot
)
$ErrorActionPreference='Stop'
$Destination = [IO.Path]::GetFullPath($Destination)
if ($ReferenceArchive) { $ReferenceArchive = (Resolve-Path -LiteralPath $ReferenceArchive).Path }
Push-Location $PSScriptRoot
$priorFlags=$env:CARGO_ENCODED_RUSTFLAGS
$priorDebug=$env:CARGO_PROFILE_RELEASE_DEBUG
$priorId=$env:VODKA_BUILD_ID
try {
    $target = if ($env:CARGO_TARGET_DIR) { [IO.Path]::GetFullPath($env:CARGO_TARGET_DIR) } else { Join-Path $PSScriptRoot 'target' }
    $release = Join-Path $target 'release'
    $version=([xml](Get-Content 'black-tea/BlackTea.csproj' -Raw)).Project.PropertyGroup.Version
    if ($version -notmatch '^\d+\.\d+\.\d+(-rc\.\d+)?$') { throw 'Unexpected launcher version.' }
    $expectedId="BLACK-TEA-$version-v0.7.5-926b76c"
    if (!$SkipCoreBuild) {
        $env:CARGO_PROFILE_RELEASE_DEBUG='0'
        $env:CARGO_ENCODED_RUSTFLAGS=@(
            '-C','target-cpu=x86-64-v3',
            "--remap-path-prefix=$env:USERPROFILE=home",
            "--remap-path-prefix=$PSScriptRoot=src",
            '-C','link-arg=/PDBALTPATH:%_PDB%'
        ) -join [char]31
        if ($VendorRoot) {
            $env:CARGO_ENCODED_RUSTFLAGS += [string][char]31 + "--remap-path-prefix=$VendorRoot=vendor"
        }
        $env:VODKA_BUILD_ID=$expectedId
        cargo build --release --locked -p larp
        if ($LASTEXITCODE -ne 0) { throw 'Rust build failed' }
    }
    $core=Join-Path $release 'black-tea-core.exe'
    $shaders=Join-Path $release 'shader-replace'
    if (!(Test-Path -LiteralPath $shaders)) { $shaders=Join-Path $PSScriptRoot 'target\shader-replace' }
    if (!(Test-Path -LiteralPath $core) -or !(Test-Path -LiteralPath "$shaders\nvidia-od\191ecaed66eea3b1.compute.dxil")) {
        throw 'Missing runtime or NVIDIA fallback shader'
    }
    # Reject stale cores even when reusing an existing Cargo output folder.
    if (![Text.Encoding]::ASCII.GetString([IO.File]::ReadAllBytes($core)).Contains("VODKA-BUILD-ID:$expectedId;")) {
        throw 'Core version mismatch. Rebuild without -SkipCoreBuild.'
    }
    if ((Get-FileHash -LiteralPath 'scripts/get-runtimes.ps1').Hash -ne 'BA11AD8E0DF025809F53A8430F3A46BA0D16D83BB72892432857B888B22389D2') {
        throw 'Runtime installer digest mismatch. Check line endings and the trusted upstream revision.'
    }
    if ((Test-Path -LiteralPath $Destination) -and (Get-ChildItem -LiteralPath $Destination -Force)) {
        throw 'Choose an empty output folder with -Destination to avoid mixing builds.'
    }
    New-Item -ItemType Directory -Force -Path $Destination | Out-Null
    dotnet publish black-tea/BlackTea.csproj -c Release --no-self-contained --artifacts-path "$target\desktop" -o $Destination -p:DebugType=None -p:DebugSymbols=false --nologo
    if ($LASTEXITCODE -ne 0) { throw 'Launcher build failed' }
    Copy-Item -LiteralPath $core -Destination $Destination
    # Use the exact allowlist from the upstream compatibility test. This excludes
    # retired replacements and build metadata even in incremental build trees.
    $pins=Get-Content 'crates\larp-gpu\tests\v072_cache_compat.rs' -Raw
    $entries=[regex]::Matches($pins,'(?m)^([a-f0-9]{64})  ((?:nvidia-od/)?[a-f0-9]{16}\.(?:mesh|vertex|pixel|compute)\.(?:dxil|views|interface|cbvs|srvs|tsrvs|tuavs))')
    if ($entries.Count -ne 182) { throw 'Review the shader manifest before packaging.' }
    $zip=$null
    if($ReferenceArchive) {
        $expected='1409b689d96a380bb0b36298226e581eb538212732ccae8a753325f211e23760'
        if((Get-FileHash -LiteralPath $ReferenceArchive).Hash -ne $expected) { throw 'Reference archive checksum mismatch.' }
        Add-Type -AssemblyName System.IO.Compression.FileSystem
        $zip=[IO.Compression.ZipFile]::OpenRead($ReferenceArchive)
    }
    try {
        foreach ($entry in $entries) {
            $name=$entry.Groups[2].Value
            $out=Join-Path $Destination "shader-replace/$name"
            New-Item -ItemType Directory -Force -Path (Split-Path $out -Parent) | Out-Null
            if($zip) {
                $item=$zip.GetEntry("shader-replace/$name")
                if(!$item) { throw "Missing reference shader $name" }
                [IO.Compression.ZipFileExtensions]::ExtractToFile($item,$out)
                if((Get-FileHash -LiteralPath $out).Hash -ne $entry.Groups[1].Value) { throw "Unexpected shader digest for $name" }
            } else {
                Copy-Item -LiteralPath (Join-Path $shaders $name) -Destination $out
            }
        }
    } finally { if ($zip) { $zip.Dispose() } }
    $licenses=Join-Path $Destination 'licenses'
    New-Item -ItemType Directory -Force -Path $licenses | Out-Null
    Copy-Item -LiteralPath 'LICENSE','README.md','README.fa.md','RELEASE_NOTES.md','UPSTREAM.md' -Destination $Destination
    New-Item -ItemType Directory -Force -Path "$Destination\docs\black-tea" | Out-Null
    Copy-Item -LiteralPath 'docs\black-tea\play.png','docs\black-tea\game.png','docs\black-tea\presets.png','docs\black-tea\prepare.png','docs\black-tea\frame.png','docs\black-tea\transfer.png' -Destination "$Destination\docs\black-tea"
    New-Item -ItemType Directory -Force -Path "$Destination\scripts" | Out-Null
    Copy-Item -LiteralPath 'scripts\get-runtimes.ps1' -Destination "$Destination\scripts"
    Copy-Item -LiteralPath 'crates\larp-gpu\d3d12ma\LICENSE.txt' -Destination "$licenses\D3D12MA-LICENSE.txt"
    Copy-Item -LiteralPath 'crates\larp-gpu\d3d12ma\NOTICES.txt' -Destination "$licenses\D3D12MA-NOTICES.txt"
    Copy-Item -LiteralPath 'crates\larp-ultrawide\CREDITS.txt' -Destination "$licenses\VI-Ultrawide-CREDITS.txt"
    Copy-Item -LiteralPath 'third-party\libdeflate-1.27\COPYING' -Destination "$licenses\libdeflate-COPYING.txt"
    Copy-Item -LiteralPath 'third-party\opus-1.5.2\COPYING' -Destination "$licenses\opus-COPYING.txt"
    Write-Output "Ready at $Destination\BLACK-TEA.exe"
} finally {
    $env:CARGO_ENCODED_RUSTFLAGS=$priorFlags
    $env:CARGO_PROFILE_RELEASE_DEBUG=$priorDebug
    $env:VODKA_BUILD_ID=$priorId
    Pop-Location
}
