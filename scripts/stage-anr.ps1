# Optional local installation of the ANR native SDK v0.2.1 for Windows x64.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$SdkRoot,
    [Parameter(Mandatory)][string]$Destination
)
$ErrorActionPreference='Stop'
$bin=Join-Path (Resolve-Path -LiteralPath $SdkRoot).Path 'bin'
$dest=Join-Path (Resolve-Path -LiteralPath $Destination).Path 'anr'
if(Test-Path -LiteralPath $dest){throw "Choose a build with no existing anr folder to avoid mixing versions."}
$manifest=Join-Path $PSScriptRoot '..\black-tea\anr.sha256'
$files=foreach ($line in Get-Content -LiteralPath $manifest) {
    if ($line -notmatch '^([0-9a-f]{64})  ([a-zA-Z0-9_./-]+)$' -or $line.Contains('..') -or $line[66] -eq '/') {throw 'Invalid ANR manifest entry'}
    $name=$line.Substring(66)
    $source=Join-Path $bin $name
    if ((Get-FileHash -LiteralPath $source -Algorithm SHA256).Hash -ne $line.Substring(0,64)) {throw "ANR 0.2.1 hash mismatch for $name"}
    [pscustomobject]@{From=$source; To=(Join-Path $dest $name)}
}
foreach ($file in $files) {
    New-Item -ItemType Directory -Path (Split-Path -Parent $file.To) -Force | Out-Null
    Copy-Item -LiteralPath $file.From -Destination $file.To
}
Write-Output "Staged $($files.Count) verified files in $dest"
