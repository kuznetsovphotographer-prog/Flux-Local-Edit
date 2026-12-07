param([Parameter(Mandatory=$true)][string]$OutputDirectory)
$ErrorActionPreference = 'Stop'
$output = [IO.Path]::GetFullPath($OutputDirectory)
if (Test-Path -LiteralPath $output) { throw "Provide a new output directory: $output" }
New-Item -ItemType Directory -Path $output | Out-Null
$windows = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..\windows')).ProviderPath
$repo = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..\..')).ProviderPath
Add-Type -AssemblyName System.IO.Compression,System.IO.Compression.FileSystem
$resources = New-Item -ItemType Directory -Path (Join-Path $output 'build-resources')
$plugin = Join-Path $repo 'plugin'
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$manifest = Join-Path $PSScriptRoot 'Installer.manifest'
$meta = Get-Content -LiteralPath (Join-Path $plugin 'manifest.json') -Raw | ConvertFrom-Json
if ($meta.id -cne 'com.local.photoshop.flux-local-edit' -or $meta.version -cne '0.6.3') { throw 'Unexpected source plugin ID or version.' }
$packageName = "$($meta.id)_PS.ccx"
$package = Join-Path $output $packageName
$bridges = @('qwen','fill','flux3')
foreach ($mode in $bridges) {
    $bridgeOptions = @('/nologo','/target:winexe','/platform:x64','/optimize+','/codepage:65001',
        '/reference:System.Windows.Forms.dll',"/win32manifest:$manifest",('/define:'+$mode.ToUpperInvariant()),
        ('/out:'+(Join-Path $resources.FullName "install-model-$mode.exe")), (Join-Path $PSScriptRoot 'bridge\ModelLauncher.cs'))
    & $csc @bridgeOptions
    if ($LASTEXITCODE -ne 0) { throw "Model bridge build failed: $mode" }
}
$zip = [IO.Compression.ZipFile]::Open($package, [IO.Compression.ZipArchiveMode]::Create)
try {
    $files = @('manifest.json','index.html','styles.css','OPENFILL-LICENSE.txt','scripts/start-comfy.cmd',
               'scripts/start-comfy.py','scripts/comfyui-path.example.txt','workflows/fill-workflow-map.json')
    foreach ($dir in @('src','icons')) {
        $files += @(Get-ChildItem -LiteralPath (Join-Path $plugin $dir) -File | Sort-Object Name | ForEach-Object { "$dir/$($_.Name)" })
    }
    foreach ($path in $files) {
        [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip,(Join-Path $plugin $path),$path,[IO.Compression.CompressionLevel]::Optimal)
    }
    foreach ($mode in $bridges) {
        $file = "install-model-$mode.exe"
        [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip,(Join-Path $resources.FullName $file),"scripts/$file",[IO.Compression.CompressionLevel]::Optimal)
    }
} finally { $zip.Dispose() }
$ccx = Get-Item -LiteralPath $package
$metadata = @{name=$packageName;id=$meta.id;version=$meta.version;size=$ccx.Length;sha=(Get-FileHash -LiteralPath $package).Hash.ToLowerInvariant()}
[IO.File]::WriteAllText((Join-Path $resources.FullName 'local-edit.json'),($metadata | ConvertTo-Json -Compress),[Text.UTF8Encoding]::new($false))
Copy-Item -LiteralPath $package -Destination (Join-Path $resources.FullName 'LocalEdit.ccx')
Copy-Item -LiteralPath (Join-Path $plugin 'scripts\start-comfy.py') -Destination $resources.FullName
Copy-Item -LiteralPath (Join-Path $repo 'tools\convert_fill_fp8.py') -Destination $resources.FullName
$assets = @('LocalEdit.ccx','local-edit.json','start-comfy.py','convert_fill_fp8.py')
$exe = Join-Path $output 'LocalEditSetup.exe'
$ico = Join-Path $resources.FullName 'LocalEdit.ico'
$png = [IO.File]::ReadAllBytes((Join-Path $repo 'plugin\icons\icon-46.png'))
$bw = [IO.BinaryWriter]::new([IO.File]::Open($ico,[IO.FileMode]::CreateNew))
try {
  $bw.Write([uint16]0); $bw.Write([uint16]1); $bw.Write([uint16]1)
  $bw.Write([byte[]]@(46,46,0,0)); $bw.Write([uint16]1); $bw.Write([uint16]32)
  $bw.Write([uint32]$png.Length); $bw.Write([uint32]22); $bw.Write($png)
} finally { $bw.Dispose() }
$references = @('System.Windows.Forms','System.Drawing','System.Core','System.Net.Http','System.Web.Extensions',
    'System.IO.Compression','System.IO.Compression.FileSystem','System.Management')
$options = @('/nologo','/target:winexe','/platform:x64','/optimize+','/codepage:65001',"/out:$exe",
    ("/win32manifest:" + (Join-Path $PSScriptRoot 'Installer.manifest')), "/win32icon:$ico")
$options += @($references | ForEach-Object { "/reference:$_.dll" })
$options += @($assets | Sort-Object | ForEach-Object { '/resource:'+(Join-Path $resources.FullName $_)+','+$_ })
$options += ('/resource:'+(Join-Path $windows 'catalog.json')+',catalog.json')
$options += @(Get-ChildItem -LiteralPath $PSScriptRoot -Filter '*.cs' -File | ForEach-Object FullName)
& $csc @options
if ($LASTEXITCODE -ne 0) { throw 'WinExe build failed.' }
Get-Item -LiteralPath $exe
Get-FileHash -LiteralPath $exe
