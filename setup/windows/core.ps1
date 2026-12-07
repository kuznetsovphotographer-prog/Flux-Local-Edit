$ErrorActionPreference = 'Stop'
$script:LocalUrl = 'http://127.0.0.1:8188'

function Read-SetupJson([string]$Path) {
    return (Get-Content -LiteralPath $Path -Raw -Encoding UTF8 | ConvertFrom-Json)
}

function Format-GiB([long]$Length) { return ('{0:0.00} GiB' -f ($Length / 1GB)) }

function Select-SetupModels($Catalog, [string]$Choice) {
    if ([string]::IsNullOrWhiteSpace($Choice)) { $Choice = 'qwen' }
    $tokens = @($Choice.ToLowerInvariant() -split '[\s,;]+' | Where-Object { $_ })
    if (!$tokens.Count) { throw 'Select at least one model.' }
    $aliases = @{ '1' = 'qwen'; '2' = 'fill'; '3' = 'flux3'; '4' = 'flux2' }
    $ids = @($tokens | ForEach-Object { if ($aliases.ContainsKey($_)) { $aliases[$_] } else { $_ } } | Select-Object -Unique)
    foreach ($id in $ids) {
        if ($id -cnotin @($Catalog.models.id)) { throw "Unknown model: $id. Use qwen, fill, flux3 or flux2." }
    }
    return @($Catalog.models | Where-Object { $_.id -in $ids })
}

function Resolve-ComfyRuntime([string]$Path) {
    $top = (Resolve-Path -LiteralPath $Path -ErrorAction Stop).ProviderPath
    $root = $top
    if (!(Test-Path -LiteralPath (Join-Path $root 'main.py') -PathType Leaf)) { $root = Join-Path $top 'ComfyUI' }
    if (!(Test-Path -LiteralPath (Join-Path $root 'main.py') -PathType Leaf)) { throw "ComfyUI main.py not found in $top." }
    $portableExe = Join-Path (Split-Path -Parent $root) 'python_embeded\python.exe'
    $venvExe = Join-Path $root 'venv\Scripts\python.exe'
    $portable = Test-Path -LiteralPath $portableExe -PathType Leaf
    $python = if ($portable) { $portableExe } else { $venvExe }
    if (!(Test-Path -LiteralPath $python -PathType Leaf)) {
        throw "Python not found at $python. Select ComfyUI Portable or a ComfyUI directory with venv\Scripts\python.exe."
    }
    $launcher = Join-Path (Split-Path -Parent $python) 'pythonw.exe'
    if (!(Test-Path -LiteralPath $launcher -PathType Leaf)) { $launcher = $python }
    return [pscustomobject]@{ Root = $root; Models = (Join-Path $root 'models'); Python = $python; Launcher = $launcher; Portable = [bool]$portable }
}

function Test-ExactFile([string]$Path, [long]$Length, [string]$Hash) {
    if (!(Test-Path -LiteralPath $Path -PathType Leaf)) { return $false }
    if ((Get-Item -LiteralPath $Path).Length -ne $Length) { return $false }
    return (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash -eq $Hash
}

function Test-ExistingFill([string]$Path) {
    # Existing FP8 checkpoints need not be byte-identical to our converter's output.
    if (!(Test-Path -LiteralPath $Path -PathType Leaf)) { return $false }
    try {
        $reader = [IO.BinaryReader]::new([IO.File]::OpenRead($Path))
        try {
            $n = $reader.ReadUInt64()
            if ($n -lt 2 -or $n -gt 16MB -or $n -ge $reader.BaseStream.Length - 8) { return $false }
            $header = [Text.Encoding]::UTF8.GetString($reader.ReadBytes([int]$n)) | ConvertFrom-Json
            $t = $header.'img_in.weight'
            $total = $reader.BaseStream.Length - 8 - [long]$n
            if (!$t -or ($t.shape -join ',') -ne '3072,384' -or $t.dtype -cne 'F8_E4M3' -or $total -lt 10GB) { return $false }
            $tensors = @($header.PSObject.Properties | Where-Object { $_.Name -cne '__metadata__' } | ForEach-Object Value)
            return ($tensors.Count -gt 100 -and ($tensors.data_offsets | Measure-Object -Maximum).Maximum -eq $total)
        } finally { $reader.Dispose() }
    } catch { return $false }
}

function Get-WeightDestination([string]$Root, $Item) {
    if ($Item.folder -notin @('diffusion_models','text_encoders','vae') -or $Item.name -cnotmatch '^[a-zA-Z0-9_.-]+\.safetensors$') {
        throw 'Invalid model destination in catalog.'
    }
    return (Join-Path (Join-Path $Root $Item.folder) $Item.name)
}

function New-ModelPlan($Selection, [string]$Root) {
    $seen = @{}
    foreach ($model in $Selection) {
        foreach ($file in $model.files) {
            $path = Get-WeightDestination $Root $file
            if ($seen.ContainsKey($path)) {
                if ($seen[$path] -ne $file.sha) { throw "Two selections require different files at $path." }
                continue
            }
            $seen[$path] = $file.sha
            $existing = Test-Path -LiteralPath $path
            if ($existing) {
                Write-Host "Checking $($file.name)..."
                $valid = if ($file.convert) { Test-ExistingFill $path } else { Test-ExactFile $path $file.size $file.sha }
                if (!$valid) { throw "Existing file differs from the required weights: $path. Nothing was overwritten." }
            }
            [pscustomobject]@{ Item=$file; Destination=$path; Existing=[bool]$existing; Model=$model.id }
        }
    }
}

function Assert-FreeSpace([string]$Path, [long]$Bytes) {
    $driveRoot = [IO.Path]::GetPathRoot([IO.Path]::GetFullPath($Path))
    $drive = [IO.DriveInfo]::new($driveRoot)
    if (!$drive.IsReady -or $drive.AvailableFreeSpace -lt $Bytes) {
        throw "Free $(Format-GiB $Bytes) on $driveRoot or choose another local drive."
    }
}

function Save-CheckedAsset([string]$Url, [string]$Destination, [long]$Length, [string]$Hash) {
    if ($Url -cnotmatch '^https://(github\.com|raw\.githubusercontent\.com|huggingface\.co)/' -or $Hash -cnotmatch '^[a-f0-9]{64}$') {
        throw 'The download is not a pinned HTTPS asset.'
    }
    if (Test-Path -LiteralPath $Destination) {
        if (Test-ExactFile $Destination $Length $Hash) { return }
        throw "Existing file differs from the expected asset: $Destination."
    }
    $folder = Split-Path -Parent $Destination
    New-Item -ItemType Directory -Path $folder -Force | Out-Null
    $partial = "$Destination.local-edit.part"
    $partialBytes = if (Test-Path -LiteralPath $partial -PathType Leaf) { (Get-Item -LiteralPath $partial).Length } else { 0 }
    if ($partialBytes -gt $Length) { throw "Oversized partial download. Move it before retrying: $partial" }
    Assert-FreeSpace $folder ($Length - $partialBytes)
    if ($partialBytes -lt $Length) {
        Write-Host "Downloading $(Split-Path -Leaf $Destination) ($(Format-GiB $Length))..."
        & curl.exe --proto '=https' --proto-redir '=https' --fail --location --retry 2 --connect-timeout 25 --continue-at - --output $partial $Url
        if ($LASTEXITCODE -ne 0) { throw "Download interrupted (curl exit $LASTEXITCODE). Run setup again to resume." }
    }
    Write-Host "Verifying $partial ..."
    if (!(Test-ExactFile $partial $Length $Hash)) { throw "SHA-256 or size mismatch. Move the unverified partial file before retrying: $partial" }
    [IO.File]::Move($partial, $Destination)
}

function Install-ComfyPortable([string]$EngineHome, $Asset, [string]$Cache, [string]$ArchiveOverride = '') {
    $target = Join-Path $EngineHome 'ComfyUI_windows_portable'
    if (Test-Path -LiteralPath $target) { return (Resolve-ComfyRuntime $target) }
    Assert-FreeSpace $EngineHome ([long]$Asset.unpackedBudget)
    $archive = $ArchiveOverride
    if (!$archive) {
        $archive = Join-Path $Cache $Asset.name
        Save-CheckedAsset $Asset.url $archive $Asset.size $Asset.sha
    } elseif (!(Test-ExactFile $archive $Asset.size $Asset.sha)) {
        throw 'Local portable archive does not match the pinned official asset.'
    }
    New-Item -ItemType Directory -Path $EngineHome -Force | Out-Null
    $stage = Join-Path $EngineHome ('.unpack-' + [guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $stage | Out-Null
    Write-Host 'Extracting the verified ComfyUI Portable archive...'
    & tar.exe -xf $archive -C $stage | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "ComfyUI archive extraction failed. Check tar support; partial extraction is in $stage." }
    $tempRoot = Join-Path $stage 'ComfyUI_windows_portable'
    $found = Resolve-ComfyRuntime $tempRoot
    if (!$found.Portable) { throw "Verified archive lacks the Portable Python layout: $tempRoot" }
    [IO.Directory]::Move($tempRoot, $target)
    if (!@(Get-ChildItem -LiteralPath $stage -Force).Count) { [IO.Directory]::Delete($stage) }
    return (Resolve-ComfyRuntime $target)
}

function Copy-CheckedWeight([string]$Source, [string]$Destination, [long]$Length, [string]$Hash) {
    if (!(Test-ExactFile $Source $Length $Hash)) { throw "File failed SHA-256 or size verification: $Source" }
    $partial = "$Destination.import-$([guid]::NewGuid().ToString('N')).part"
    Assert-FreeSpace $Destination $Length
    [IO.File]::Copy($Source, $partial, $false)
    if (!(Test-ExactFile $partial $Length $Hash)) { throw "Copied file failed verification: $partial" }
    [IO.File]::Move($partial, $Destination)
}

function Get-ModelUrl($Item) {
    return "https://huggingface.co/$($Item.repo)/resolve/$($Item.revision)/$($Item.path)"
}

function Get-GatedSource($Item, [long]$Length, [string]$Downloads) {
    $leaf = Split-Path -Leaf $Item.path
    $files = if ($Downloads) { @(Join-Path $Downloads $leaf) } else { @() }
    foreach ($file in $files) {
        if ((Test-Path -LiteralPath $file -PathType Leaf) -and (Test-ExactFile $file $Length $Item.sha)) { return $file }
    }
    Write-Host "Sign in and accept the terms yourself: https://huggingface.co/$($Item.repo)"
    Write-Host "Download the exact file: $(Get-ModelUrl $Item)?download=true"
    Write-Host "Expected: $leaf ($(Format-GiB $Length)). No token is required by this setup."
    $path = (Read-Host 'Paste the path of the completed download, or press Enter to stop and resume later').Trim().Trim('"')
    if (!$path) { throw 'Waiting for the gated file. Nothing was removed; rerun setup when ready.' }
    if (!(Test-ExactFile $path $Length $Item.sha)) { throw "Download does not match the required SHA-256: $path" }
    return (Resolve-Path -LiteralPath $path).ProviderPath
}

function Install-ModelPlan($Plan, $Runtime, [string]$Downloads, [string]$Converter) {
    $available = @{}
    foreach ($entry in @($Plan | Where-Object Existing)) {
        if (!$entry.Item.convert) { $available[$entry.Item.sha] = $entry.Destination }
    }
    foreach ($entry in @($Plan | Where-Object { !$_.Existing })) {
        $file = $entry.Item
        $destination = $entry.Destination
        New-Item -ItemType Directory -Path (Split-Path -Parent $destination) -Force | Out-Null
        if ($file.convert) {
            $source = Get-GatedSource $file $file.sourceSize $Downloads
            Assert-FreeSpace $destination $file.size
            Write-Host 'Preparing FP8 from the verified official FLUX.1 Fill checkpoint. Original source will be kept.'
            & $Runtime.Python -s $Converter $source $destination | Out-Host
            if ($LASTEXITCODE -ne 0 -or !(Test-ExistingFill $destination)) { throw 'FLUX.1 Fill FP8 conversion failed.' }
        } elseif ($available.ContainsKey($file.sha)) {
            Copy-CheckedWeight $available[$file.sha] $destination $file.size $file.sha
        } elseif ($file.gated) {
            $source = Get-GatedSource $file $file.size $Downloads
            Copy-CheckedWeight $source $destination $file.size $file.sha
        } else {
            Save-CheckedAsset (Get-ModelUrl $file) $destination $file.size $file.sha
        }
        if (!$file.convert) { $available[$file.sha] = $destination }
        Write-Host "Ready: $($file.name)"
    }
}

function Test-LoopbackListener {
    $tcp = [Net.Sockets.TcpClient]::new()
    try {
        $connect = $tcp.ConnectAsync([Net.IPAddress]::Loopback, ([uri]$script:LocalUrl).Port)
        if (!$connect.Wait(4000)) { throw 'Could not determine whether the local port is free.' }
        return $tcp.Connected
    } catch {
        $cause = $_.Exception.GetBaseException()
        if ($cause -is [Net.Sockets.SocketException] -and $cause.SocketErrorCode -eq [Net.Sockets.SocketError]::ConnectionRefused) { return $false }
        throw
    } finally { $tcp.Dispose() }
}

function Get-LocalComfyJson([string]$Path) {
    # Do not send localhost requests through a system proxy or follow redirects.
    $request = [Net.HttpWebRequest]::Create("$script:LocalUrl$Path")
    $request.Proxy = $null
    $request.AllowAutoRedirect = $false
    $request.Timeout = 5000
    $request.ReadWriteTimeout = 10000
    $response = $request.GetResponse()
    try {
        if ([int]$response.StatusCode -ne 200) { throw 'Unexpected loopback HTTP response.' }
        $reader = [IO.StreamReader]::new($response.GetResponseStream())
        try { return ($reader.ReadToEnd() | ConvertFrom-Json) } finally { $reader.Dispose() }
    } finally { $response.Dispose() }
}

function Read-ComfyStatus {
    if (!(Test-LoopbackListener)) { return $null }
    try { $data = Get-LocalComfyJson '/system_stats' }
    catch { throw 'Cannot verify the service on port 8188. Setup will not stop or replace that service.' }
    if (!$data.system.comfyui_version) { throw 'A different service is listening on port 8188.' }
    return $data
}

function Get-ComfyInfo { return (Get-LocalComfyJson '/object_info') }

function Get-InputOptions($Spec) {
    if ($null -eq $Spec) { return @() }
    if ($Spec[0] -is [Array]) { return @($Spec[0]) }
    if ($Spec.Count -gt 1) { return @($Spec[1].options) }
    return @()
}

function Assert-ComfyLoaders($Info, $Selection) {
    $missing = @()
    foreach ($m in $Selection) {
        foreach ($node in $m.nodes) { if (!$Info.$node) { $missing += $node } }
        foreach ($f in $m.files) {
            $choices = switch ($f.folder) {
                'diffusion_models' { Get-InputOptions $Info.UNETLoader.input.required.unet_name }
                'text_encoders' { Get-InputOptions $Info.CLIPLoader.input.required.clip_name }
                'vae' { Get-InputOptions $Info.VAELoader.input.required.vae_name }
            }
            if ($f.name -cnotin $choices) { $missing += $f.name }
        }
        if ($m.id -eq 'flux3' -and 'flux3' -cnotin (Get-InputOptions $Info.CLIPLoader.input.required.type)) { $missing += 'CLIPLoader type flux3' }
    }
    if ($missing.Count) {
        throw ("ComfyUI cannot see required nodes or weights: " + (($missing | Select-Object -Unique) -join ', ') +
          ". If you reused an existing server, check its model paths and restart it yourself, then rerun setup.")
    }
}

function Save-ComfyLauncher($Runtime, [string]$ModelRoot, [string]$LocalData, [string]$LauncherSources) {
    New-Item -ItemType Directory -Path $LocalData -Force | Out-Null
    $overlay = [IO.Path]::GetFullPath($Runtime.Models) -ne [IO.Path]::GetFullPath($ModelRoot)
    $utf8 = [Text.UTF8Encoding]::new($false)
    if ($overlay) {
        # JSON is supported by the YAML parser and avoids path quoting problems.
        $extra = @{ local_edit = @{ base_path=$ModelRoot; diffusion_models='diffusion_models'; text_encoders='text_encoders'; vae='vae' } }
        [IO.File]::WriteAllText((Join-Path $LocalData 'setup-extra-model-paths.json'), (ConvertTo-Json -Depth 4 $extra), $utf8)
    }
    $config = @{ root=$Runtime.Root; portable=$Runtime.Portable; useModelOverlay=$overlay }
    [IO.File]::WriteAllText((Join-Path $LocalData 'comfyui.json'), (ConvertTo-Json $config), $utf8)
    [IO.File]::WriteAllText((Join-Path $LocalData 'comfy-python.txt'), $Runtime.Launcher + [Environment]::NewLine, $utf8)
    foreach ($name in @('start-comfy.cmd','start-comfy.py')) {
        Copy-Item -LiteralPath (Join-Path $LauncherSources $name) -Destination (Join-Path $LocalData $name) -Force
    }
}

function Wait-ForComfy([string]$LocalData) {
    $status = Read-ComfyStatus
    if ($status) { return $status }
    $launcher = Join-Path $LocalData 'start-comfy.py'
    $python = (Get-Content -LiteralPath (Join-Path $LocalData 'comfy-python.txt') -Raw -Encoding UTF8).Trim()
    Start-Process -FilePath $python -ArgumentList ('-s "' + $launcher + '"') -WorkingDirectory $LocalData -WindowStyle Hidden
    $deadline = [Diagnostics.Stopwatch]::StartNew()
    while ($deadline.Elapsed.TotalSeconds -lt 150) {
        Start-Sleep -Seconds 1
        try { $status = Read-ComfyStatus; if ($status) { return $status } }
        catch {
            # The process we just launched may accept TCP connections before startup completes.
            if ($deadline.Elapsed.TotalSeconds -ge 150) { throw }
        }
    }
    throw "ComfyUI did not answer. Read $LocalData\comfy-launch.log and comfy-server.log."
}
