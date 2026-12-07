$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'core.ps1')
function Assert-Setup($Condition, [string]$Message) { if (!$Condition) { throw $Message } }
function Assert-Failure([scriptblock]$Action, [string]$Pattern) {
    $caught = $false
    try { & $Action | Out-Null } catch { $caught = $_.Exception.Message -like "*$Pattern*" }
    Assert-Setup $caught "Expected failure: $Pattern"
}
$catalog = Read-SetupJson (Join-Path $PSScriptRoot 'catalog.json')
Assert-Setup ((@(Select-SetupModels $catalog '')).id -ceq 'qwen') 'Wrong default'
Assert-Setup (((Select-SetupModels $catalog '2,3 3;4').id -join ',') -ceq 'fill,flux3,flux2') 'Wrong multi-selection'
Assert-Failure { Select-SetupModels $catalog 'bad' } 'Unknown model'
Assert-Failure { Select-SetupModels $catalog ' , ' } 'at least one'
Assert-Setup ($catalog.models[3].panel -ceq 'Flux2 Klein') 'Legacy selection must use a separate panel'
Assert-Setup ($catalog.models[0].files.Count -eq 3) 'Wrong Qwen package'
Assert-Setup ($catalog.models[1].files.Count -eq 4) 'Fill requires diffusion, both encoders and VAE'
Assert-Setup ($catalog.models[2].files.Count -eq 3) 'FLUX 3 must not include a prompt upsampler'
foreach ($m in $catalog.models) {
    foreach ($f in $m.files) {
        Assert-Setup ($f.sha -cmatch '^[a-f0-9]{64}$' -and $f.revision -cmatch '^[a-f0-9]{40}$' -and $f.size -gt 0) "Unpinned file $($f.name)"
    }
}

$fixture = Join-Path ([IO.Path]::GetTempPath()) ('LocalEdit-fixture-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $fixture | Out-Null
$fakeComfy = Join-Path $fixture 'archive\ComfyUI_windows_portable'
$fixtureMain = Join-Path $fakeComfy 'ComfyUI\main.py'
$fakePython = Join-Path $fakeComfy 'python_embeded\python.exe'
New-Item -ItemType Directory -Path (Split-Path $fakePython -Parent), (Split-Path $fixtureMain -Parent) -Force | Out-Null
[IO.File]::WriteAllText($fixtureMain, '# fixture only')
[IO.File]::WriteAllText($fakePython, 'portable path fixture; not executable')
$archive = Join-Path $fixture 'fixture.7z'
& tar.exe --format 7zip -cf $archive -C (Join-Path $fixture 'archive') ComfyUI_windows_portable
if ($LASTEXITCODE -ne 0) { throw 'Could not build the portable-layout 7z fixture.' }
$fixtureAsset = @{ size=(Get-Item -LiteralPath $archive).Length; sha=(Get-FileHash -LiteralPath $archive).Hash.ToLowerInvariant(); unpackedBudget=1024 }
$fixtureInstall = Join-Path $fixture 'installed'
$runtime = Install-ComfyPortable $fixtureInstall $fixtureAsset $fixture $archive
Assert-Setup ($runtime.Portable -and (Test-Path -LiteralPath $runtime.Python -PathType Leaf)) 'Portable resolution failed'
$again = Install-ComfyPortable $fixtureInstall $fixtureAsset $fixture
Assert-Setup ($again.Root -ceq $runtime.Root) 'Did not reuse the installed runtime'
Assert-Failure { Resolve-ComfyRuntime $fixture } 'main.py not found'
$venvRoot = Join-Path $fixture 'manual'
$venvExe = Join-Path $venvRoot 'venv\Scripts\python.exe'
New-Item -ItemType Directory -Path (Split-Path $venvExe -Parent) -Force | Out-Null
[IO.File]::WriteAllText((Join-Path $venvRoot 'main.py'), '# fixture only')
[IO.File]::WriteAllText($venvExe, 'venv path fixture')
Assert-Setup (!(Resolve-ComfyRuntime $venvRoot).Portable) 'Manual resolution failed'

$testWeight = Join-Path $fixture 'download.safetensors'
[IO.File]::WriteAllText($testWeight, 'pin check fixture')
$item = [pscustomobject]@{ folder='vae'; name='fixture.safetensors'; sha=(Get-FileHash -LiteralPath $testWeight).Hash.ToLowerInvariant(); size=(Get-Item -LiteralPath $testWeight).Length }
$m = [pscustomobject]@{id='fixture';files=@($item)}
$modelsPath = Join-Path $fixture 'models'
$want = @(New-ModelPlan @($m,$m) $modelsPath)
Assert-Setup ($want.Count -eq 1 -and !$want[0].Existing) 'Deduplication failed'
$dest = $want[0].Destination
New-Item -ItemType Directory -Path (Split-Path $dest -Parent) -Force | Out-Null
Copy-CheckedWeight $testWeight $dest $item.size $item.sha
Assert-Setup ((New-ModelPlan @($m) $modelsPath).Existing) 'Did not reuse a verified model'
[IO.File]::WriteAllText($dest, 'user-owned file')
Assert-Failure { New-ModelPlan @($m) $modelsPath } 'Nothing was overwritten'
Assert-Setup ([IO.File]::ReadAllText($dest) -ceq 'user-owned file') 'Overwrote an existing weight'
Assert-Failure { Copy-CheckedWeight $testWeight $dest $item.size ('0' * 64) } 'failed SHA-256'

$infoJson = '{"CLIPLoader":{"input":{"required":{"type":["COMBO",{"options":["flux3"]}],"clip_name":[["clip"]]}}}}'
$spec = ($infoJson | ConvertFrom-Json).CLIPLoader.input.required
Assert-Setup ('flux3' -cin (Get-InputOptions $spec.type)) 'Current combo shape not detected'
Assert-Setup ('clip' -cin (Get-InputOptions $spec.clip_name)) 'Legacy combo shape not detected'
Assert-Failure { Assert-ComfyLoaders ($infoJson | ConvertFrom-Json) (Select-SetupModels $catalog 'flux3') } 'cannot see required'

Write-Host 'PASS: selection defaults, catalog, 7z portable layout, reuse, venv, checksums, no overwrite, ComfyUI loader formats.'
Write-Host "Test files: $fixture"
