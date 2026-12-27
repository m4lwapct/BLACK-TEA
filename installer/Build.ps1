# BLACK-TEA | GPL-3.0-or-later
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Portable,
    [string]$Output = (Join-Path $PSScriptRoot '..\dist'),
    [switch]$Fixture
)
$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
$zip=(Resolve-Path -LiteralPath $Portable).Path
$out=[IO.Path]::GetFullPath($Output)
$intermediate=Join-Path $out 'obj-setup'
New-Item -ItemType Directory -Force $intermediate|Out-Null
$version=([xml](Get-Content "$root\black-tea\BlackTea.csproj" -Raw)).Project.PropertyGroup.Version
if ($version -notmatch '^(\d+\.\d+\.\d+)(?:-rc\.(\d+))?$') {throw 'Review version format'}
$numeric=$Matches[1]+'.'+[int]$Matches[2]
$net="$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"
$compiler="$net\csc.exe"
$icon="$root\black-tea\tea.ico"
$common=@('/nologo','/target:winexe','/platform:x64','/optimize+','/debug-','/codepage:65001','/utf8output','/warnaserror+',"/win32icon:$icon","/win32manifest:$PSScriptRoot\app.manifest",'/r:Microsoft.CSharp.dll','/r:System.Core.dll')
$binary='BLACK-TEA-Setup-x64.exe'
if ($Fixture) {$common+='/define:FIXTURE';$binary='SetupFixture.exe'}
Add-Type -AssemblyName System.IO.Compression.FileSystem
$package=[IO.Compression.ZipFile]::OpenRead($zip)
$sha=[Security.Cryptography.SHA256]::Create()
$files=@{}
try {
    foreach ($entry in $package.Entries) {
        $parts=$entry.FullName.Split('/',2)
        if ($entry.Name -eq '' -or $parts.Count -ne 2 -or $parts[0] -notmatch '^BLACK-TEA-[A-Za-z0-9.-]+$') {throw 'Unexpected portable layout'}
        $path=$parts[1].Replace('/','\')
        if ($path -match '(^|\\)\.{1,2}(\\|$)|[:"]' -or $files.ContainsKey($path)) {throw "Invalid entry $path"}
        $inputStream=$entry.Open()
        try { $files[$path]=[BitConverter]::ToString($sha.ComputeHash($inputStream)).Replace('-','') }
        finally { $inputStream.Dispose() }
    }
} finally { $package.Dispose(); $sha.Dispose() }
$required=@('BLACK-TEA-Full-Rate.cmd','BLACK-TEA.exe','BLACK-TEA.dll','BLACK-TEA.deps.json','BLACK-TEA.runtimeconfig.json','black-tea-core.exe',
    'README.fa.md','README.md','RELEASE_NOTES.md','UPSTREAM.md','LICENSE','scripts\get-runtimes.ps1',
    'licenses\D3D12MA-LICENSE.txt','licenses\D3D12MA-NOTICES.txt','licenses\libdeflate-COPYING.txt','licenses\opus-COPYING.txt','licenses\VI-Ultrawide-CREDITS.txt')
$required+=@('play','game','presets','prepare','frame','transfer')|ForEach-Object {"docs\black-tea\$_.png"}
$pins=Get-Content "$root\crates\larp-gpu\tests\v072_cache_compat.rs" -Raw
foreach($m in [regex]::Matches($pins,'(?m)^([a-f0-9]{64})  ((?:nvidia-od/)?[a-f0-9]{16}\.(?:mesh|vertex|pixel|compute)\.(?:dxil|views|interface|cbvs|srvs|tsrvs|tuavs))')) {
    $required+='shader-replace\'+$m.Groups[2].Value.Replace('/','\')
    $required+='shader-radeon\'+$m.Groups[2].Value.Replace('/','\')
}
if($required.Count -ne 387 -or (Compare-Object $required @($files.Keys))) {throw 'Portable contents do not match the release allowlist.'}
if($files['scripts\get-runtimes.ps1'] -ne '72B85C468DC4A3F493D47729E3F704D41AD5B4A0ABCAD4F61E82AFB0BBA5C3BE'){throw 'Runtime script mismatch'}
$manifest="$intermediate\manifest.txt"
$runtime="$intermediate\runtime.txt"
$files.Keys|Sort-Object|ForEach-Object { $files[$_]+' '+$_ }|Set-Content $manifest -Encoding ascii
$catalog=Get-Content "$root\scripts\get-runtimes.ps1" -Raw
if((Get-FileHash "$root\scripts\get-runtimes.ps1").Hash -ne $files['scripts\get-runtimes.ps1']) {throw 'Local runtime catalog mismatch'}
$remote="$intermediate\downloads.txt"
$downloads=@()
$runtimeFiles=foreach($pkg in 'D3D12','DLSS','Streamline') {
    $block=[regex]::Match($catalog,"(?ms)^    "+$pkg+" = @\{.*?^    \}").Value
    $folder=[regex]::Match($block,"Folder = '([^']+)'").Groups[1].Value
    $url=[regex]::Match($block,"Archive = '([^']+)'").Groups[1].Value
    $digest=[regex]::Match($block,"ArchiveSha256 = '([^']+)'").Groups[1].Value
    if ($pkg -eq 'DLSS') {$url=[regex]::Match($catalog,'(?m)^\$dlss = ''([^'']+)''').Groups[1].Value.Replace('https://github.com/NVIDIA/DLSS/raw/','https://raw.githubusercontent.com/NVIDIA/DLSS/')}
    if(!$url.StartsWith('https://') -or ($pkg -ne 'DLSS' -and !$digest)) {throw 'Missing download URL or archive digest'}
    foreach($m in [regex]::Matches($block,"New-RuntimeFile '([^']+)' '([a-fA-F0-9]{64})'(?: '([^']+)')?")) {
        $source=$m.Groups[3].Value
        if (!$source) {$source=$m.Groups[1].Value}
        $downloads+=($folder+'\'+$m.Groups[1].Value+'|'+$source+'|'+$url+'|'+$digest)
        $m.Groups[2].Value.ToUpperInvariant()+' '+$folder+'\'+$m.Groups[1].Value
    }
}
if($runtimeFiles.Count -ne 15){throw 'Review the graphics file list.'}
$downloads|Set-Content $remote -Encoding ascii
$runtimeFiles|Set-Content $runtime -Encoding ascii
$shared=@("$PSScriptRoot\Common.cs","/resource:$manifest,release","/resource:$runtime,runtime")
$build="$intermediate\Build.cs"
$remove="$intermediate\Uninstall.exe"
$attrs="[assembly:System.Reflection.AssemblyFileVersion(""$numeric"")] [assembly:System.Reflection.AssemblyProduct(""BLACK-TEA"")]"
$identity="internal static class Build {internal const string Version=""$version"";"
Set-Content $build ($attrs+$identity+'}') -Encoding ascii
& $compiler @common "/out:$remove" @shared /r:System.Windows.Forms.dll "$PSScriptRoot\Remove.cs" $build
if ($LASTEXITCODE) {throw 'Uninstaller build failed.'}
$constants='internal const string PackageHash="'+(Get-FileHash $zip).Hash+'", RemoveHash="'+(Get-FileHash $remove).Hash+'";}'
Set-Content $build ($attrs+$identity+$constants) -Encoding ascii
$refs=@('WindowsBase','PresentationFramework','PresentationCore')|ForEach-Object {"/r:$net\WPF\$_.dll"}
& $compiler @common "/out:$out\$binary" @shared @refs /r:System.Windows.Forms.dll /r:System.Xaml.dll /r:System.Web.Extensions.dll /r:System.IO.Compression.dll "/resource:$zip,portable" "/resource:$remove,remove" "/resource:$root\black-tea\RedTea.png,art" "/resource:$icon,icon" "/resource:$remote,downloads" "$PSScriptRoot\Install.cs" "$PSScriptRoot\Wizard.cs" "$PSScriptRoot\Fixture.cs" $build
if ($LASTEXITCODE) {throw 'Setup build failed.'}
Write-Output "Built $out\$binary"
