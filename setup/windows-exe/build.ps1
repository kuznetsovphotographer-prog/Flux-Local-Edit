param([Parameter(Mandatory=$true)][string]$OutputDirectory)
$ErrorActionPreference = 'Stop'
$output = [IO.Path]::GetFullPath($OutputDirectory)
if (Test-Path -LiteralPath $output) { throw "Provide a new output directory: $output" }
New-Item -ItemType Directory -Path $output | Out-Null
$windows = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..\windows')).ProviderPath
$repo = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..\..')).ProviderPath
$existingZip = Join-Path $windows 'preview\LocalEdit-Windows-RTX-0.6.1-preview.zip'
$zipHash = 'A3BABEEDE6E2CB56AAC294AF706B53CC7C4E91B2098705F502ECF7BA188CAEF4'
if ((Get-FileHash -LiteralPath $existingZip -Algorithm SHA256).Hash -ne $zipHash) { throw 'Unverified reference package.' }
Add-Type -AssemblyName System.IO.Compression.FileSystem
$resources = New-Item -ItemType Directory -Path (Join-Path $output 'build-resources')
$zip = [IO.Compression.ZipFile]::OpenRead($existingZip)
try {
    $assets = @{
        'packages/com.local.photoshop.flux-local-edit_PS.ccx'='LocalEdit.ccx'
        'packages/local-edit.json'='local-edit.json'
        'launcher/start-comfy.py'='start-comfy.py'
        'convert_fill_fp8.py'='convert_fill_fp8.py'
    }
    foreach ($name in $assets.Keys) {
        $entry = $zip.GetEntry("LocalEdit-Windows-Setup/$name")
        if (!$entry) { throw "Missing reference asset $name" }
        [IO.Compression.ZipFileExtensions]::ExtractToFile($entry,(Join-Path $resources.FullName $assets[$name]),$false)
    }
} finally { $zip.Dispose() }
$meta = Get-Content -LiteralPath (Join-Path $resources.FullName 'local-edit.json') -Raw | ConvertFrom-Json
$ccx = Get-Item -LiteralPath (Join-Path $resources.FullName 'LocalEdit.ccx')
if ($meta.id -cne 'com.local.photoshop.flux-local-edit' -or $meta.version -cne '0.6.1' -or
    $ccx.Length -ne $meta.size -or (Get-FileHash -LiteralPath $ccx.FullName).Hash -ne $meta.sha) { throw 'CCX content mismatch.' }
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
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
$options += @($assets.Values | Sort-Object | ForEach-Object { '/resource:'+(Join-Path $resources.FullName $_)+','+$_ })
$options += ('/resource:'+(Join-Path $windows 'catalog.json')+',catalog.json')
$options += @(Get-ChildItem -LiteralPath $PSScriptRoot -Filter '*.cs' -File | ForEach-Object FullName)
& $csc @options
if ($LASTEXITCODE -ne 0) { throw 'WinExe build failed.' }
Get-Item -LiteralPath $exe
Get-FileHash -LiteralPath $exe
