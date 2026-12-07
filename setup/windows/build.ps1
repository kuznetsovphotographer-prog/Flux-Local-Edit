param([Parameter(Mandatory=$true)][string]$OutputDirectory)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression.FileSystem
Add-Type -AssemblyName System.IO.Compression
$repo = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..\..')).ProviderPath
$plugin = Join-Path $repo 'plugin'
$output = [IO.Path]::GetFullPath($OutputDirectory)
if (Test-Path -LiteralPath $output) { throw "Choose a new output directory: $output" }
$stage = Join-Path $output 'LocalEdit-Windows-Setup'
$packageDir = Join-Path $stage 'packages'
$launcherDir = Join-Path $stage 'launcher'
New-Item -ItemType Directory -Path $packageDir, $launcherDir -Force | Out-Null
$manifest = Get-Content -LiteralPath (Join-Path $plugin 'manifest.json') -Raw -Encoding UTF8 | ConvertFrom-Json
if ($manifest.id -cne 'com.local.photoshop.flux-local-edit' -or $manifest.host.app -cne 'PS') { throw 'Unexpected source package.' }
$name = 'com.local.photoshop.flux-local-edit_PS.ccx'
$package = Join-Path $packageDir $name
$runtime = @('manifest.json','index.html','styles.css','OPENFILL-LICENSE.txt','scripts/start-comfy.cmd','scripts/start-comfy.py','scripts/comfyui-path.example.txt','workflows/fill-workflow-map.json')
foreach ($directory in @('src','icons')) {
    $runtime += @(Get-ChildItem -LiteralPath (Join-Path $plugin $directory) -File | Sort-Object Name | ForEach-Object { "$directory/$($_.Name)" })
}
$ccx = [IO.Compression.ZipFile]::Open($package, [IO.Compression.ZipArchiveMode]::Create)
try {
    foreach ($path in $runtime) {
        [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($ccx, (Join-Path $plugin $path), $path, [IO.Compression.CompressionLevel]::Optimal) | Out-Null
    }
} finally { $ccx.Dispose() }

foreach ($file in @('SETUP_LOCAL_EDIT.cmd','setup.ps1','core.ps1','catalog.json','README_RU.md')) {
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot $file) -Destination $stage
}
Copy-Item -LiteralPath (Join-Path $repo 'tools/convert_fill_fp8.py') -Destination $stage
foreach ($file in @('start-comfy.cmd','start-comfy.py')) {
    Copy-Item -LiteralPath (Join-Path $plugin "scripts/$file") -Destination $launcherDir
}
$packageMeta = @{name=$name; id=$manifest.id; version=$manifest.version; size=(Get-Item -LiteralPath $package).Length; sha=(Get-FileHash -LiteralPath $package -Algorithm SHA256).Hash.ToLowerInvariant()}
[IO.File]::WriteAllText((Join-Path $packageDir 'local-edit.json'), (ConvertTo-Json $packageMeta), [Text.UTF8Encoding]::new($false))
$archive = Join-Path $output "LocalEdit-Windows-RTX-$($manifest.version)-preview.zip"
[IO.Compression.ZipFile]::CreateFromDirectory($stage, $archive, [IO.Compression.CompressionLevel]::Optimal, $true)
[pscustomobject]@{ Zip=$archive; Ccx=$package; SHA256=(Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash }
