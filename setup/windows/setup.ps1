param(
    [string]$Models,
    [string]$ComfyRoot,
    [string]$InstallFolder,
    [string]$ExternalModelRoot,
    [string]$DownloadsFolder = (Join-Path $env:USERPROFILE 'Downloads'),
    [string]$PortableArchive,
    [switch]$OnlyWeights,
    [switch]$DryRun
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'core.ps1')
Add-Type -AssemblyName System.IO.Compression.FileSystem

function Read-PortableChoice([string]$Default, [string]$Saved) {
    if ($Saved) { Write-Host "Previously configured ComfyUI: $Saved"; $choice = Read-Host 'Enter to reuse, NEW for Portable, or enter another existing ComfyUI folder'; if (!$choice) { return $Saved } }
    else { $choice = Read-Host 'Enter to install Portable, or enter the path to an existing ComfyUI folder' }
    if (!$choice -or $choice.Trim() -ieq 'NEW') { Write-Host "Portable will be installed in $Default"; return '' }
    return $choice.Trim().Trim('"')
}

function Assert-CcxPackage([string]$Path, $Expected) {
    if (!(Test-ExactFile $Path $Expected.size $Expected.sha)) { throw "CCX failed the integrity check: $Path" }
    $package = [IO.Compression.ZipFile]::OpenRead($Path)
    try {
        $entry = $package.GetEntry('manifest.json')
        if (!$entry) { throw 'CCX has no root manifest.' }
        $content = [IO.StreamReader]::new($entry.Open())
        try { $manifest = $content.ReadToEnd() | ConvertFrom-Json } finally { $content.Dispose() }
        if ($manifest.id -cne $Expected.id -or $manifest.version -cne $Expected.version -or $manifest.host.app -cne 'PS') {
            throw "Wrong Photoshop package: $Path"
        }
    } finally { $package.Dispose() }
}

function Find-InstalledPlugin($Expected) {
    $common = if ($env:CommonProgramW6432) { $env:CommonProgramW6432 } else { $env:CommonProgramFiles }
    foreach ($base in @($common, $env:APPDATA)) {
        if (!$base) { continue }
        $external = Join-Path $base 'Adobe\UXP\Plugins\External'
        if (!(Test-Path -LiteralPath $external -PathType Container)) { continue }
        foreach ($folder in (Get-ChildItem -LiteralPath $external -Filter "$($Expected.id)_*" -Directory)) {
            $manifestPath = Join-Path $folder.FullName 'manifest.json'
            if (!(Test-Path -LiteralPath $manifestPath -PathType Leaf)) { continue }
            try {
                $candidate = Read-SetupJson $manifestPath
                if ($candidate.id -ceq $Expected.id -and ([version]$candidate.version) -ge ([version]$Expected.version)) { return $candidate.version }
            } catch { continue }
        }
    }
    return $null
}

function Install-AdobePackage([string]$Path, $Expected, [string]$AdobeAgent) {
    Assert-CcxPackage $Path $Expected
    $previous = Find-InstalledPlugin $Expected
    if ($previous) {
        Write-Host "$($Expected.id) $previous is already installed; leaving it in place."
        return
    }
    if (Get-Process -Name 'Photoshop' -ErrorAction SilentlyContinue) {
        throw 'Close Photoshop and rerun setup. The completed downloads will be reused.'
    }
    Write-Host "Installing $($Expected.id) $($Expected.version) through Adobe. Confirm the Windows elevation prompt."
    $call = Start-Process -FilePath $AdobeAgent -ArgumentList ('/install "' + $Path + '"') `
        -Verb RunAs -WorkingDirectory ($env:SystemDrive + '\') -Wait -PassThru
    if ($call.ExitCode -ne 0) {
        throw "Adobe installation failed (exit $($call.ExitCode)). See $env:ProgramData\Adobe\UPI\Log\Upia.log."
    }
    if (!(Find-InstalledPlugin $Expected)) {
        throw 'Adobe returned success but no matching installed manifest was found. Check Creative Cloud Desktop, then reload Photoshop.'
    }
}

try {
    if (![Environment]::Is64BitOperatingSystem) { throw 'This kit requires 64-bit Windows.' }
    $catalog = Read-SetupJson (Join-Path $PSScriptRoot 'catalog.json')
    if (!$Models -and !$DryRun) {
        Write-Host 'Local Edit: Photoshop + ComfyUI setup (Windows x64, NVIDIA RTX)'
        Write-Host 'Select models by number (e.g. 1,3), or press Enter for Qwen only:'
        for ($i=0; $i -lt $catalog.models.Count; $i++) {
            $m = $catalog.models[$i]
            $bytes = ($m.files | Measure-Object -Property size -Sum).Sum
            Write-Host "  $($i+1) $($m.name)  [$(Format-GiB $bytes) on disk]  $($m.panel)"
        }
        $Models = Read-Host 'Choice'
    }
    $selected = @(Select-SetupModels $catalog $Models)
    $localData = Join-Path $env:LOCALAPPDATA 'LocalEdit'
    $basePath = if ($InstallFolder) { [IO.Path]::GetFullPath($InstallFolder) } else { Join-Path $localData 'engine' }
    $defaultPortable = Join-Path $basePath 'ComfyUI_windows_portable'
    $savedConfig = Join-Path $localData 'comfyui.json'
    $saved = if (Test-Path -LiteralPath $savedConfig -PathType Leaf) { (Read-SetupJson $savedConfig).root } else { '' }
    if (!$ComfyRoot -and !$InstallFolder -and !$DryRun) { $ComfyRoot = Read-PortableChoice $defaultPortable $saved }
    $target = if ($ComfyRoot) { $ComfyRoot } else { $defaultPortable }
    $runtime = if (Test-Path -LiteralPath $target) { Resolve-ComfyRuntime $target } else { $null }
    if (!$runtime -and $ComfyRoot) { throw "Existing ComfyUI was not found: $ComfyRoot" }
    $modelsPath = if ($ExternalModelRoot) { (Resolve-Path -LiteralPath $ExternalModelRoot).ProviderPath } elseif ($runtime) { $runtime.Models } else { Join-Path $defaultPortable 'ComfyUI\models' }
    $plan = @(New-ModelPlan $selected $modelsPath)
    $pending = @($plan | Where-Object { !$_.Existing })
    $payload = [long](($pending | ForEach-Object { $_.Item.size } | Measure-Object -Sum).Sum)
    $fillSource = [long](($pending | Where-Object { $_.Item.convert } | ForEach-Object { $_.Item.sourceSize } | Measure-Object -Sum).Sum)
    Write-Host ''
    Write-Host "Selected: $($selected.name -join ', ')"
    Write-Host "ComfyUI: $target"
    Write-Host "Models: $modelsPath"
    Write-Host "Additional model space: $(Format-GiB $payload)."
    if ($fillSource) { Write-Host "FLUX.1 Fill also requires the original $(Format-GiB $fillSource) checkpoint if you do not already have the verified FP8 file." }
    if (!$runtime) { Write-Host "ComfyUI Portable: $(Format-GiB $catalog.portable.size) download; allow another $(Format-GiB $catalog.portable.unpackedBudget) for extraction." }
    if ($DryRun) { return }

    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    $principal = [Security.Principal.WindowsPrincipal]::new($identity)
    if ($principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
        throw 'Run setup as a normal user. Only Adobe requests elevation at the end.'
    }
    if ((Get-CimInstance Win32_Processor -ErrorAction Stop | Where-Object Architecture -eq 9 | Measure-Object).Count -lt 1) { throw 'This kit requires Windows x64; ARM64 is not supported.' }
    $gpu = @(Get-CimInstance Win32_VideoController | Where-Object Name -Match 'NVIDIA.*RTX')
    if (!$gpu.Count) { throw 'No NVIDIA RTX adapter was detected. Install the official NVIDIA driver or use the manual instructions.' }
    Get-Command curl.exe, tar.exe -ErrorAction Stop | Out-Null
    $needsLocal = ($selected.id | Where-Object { $_ -ne 'flux2' } | Measure-Object).Count -gt 0
    $needsLegacy = 'flux2' -in $selected.id
    $packages = Join-Path $PSScriptRoot 'packages'
    $local = $null
    if (!$OnlyWeights) {
        $common = if ($env:CommonProgramW6432) { $env:CommonProgramW6432 } else { $env:CommonProgramFiles }
        $upia = Join-Path $common 'Adobe\Adobe Desktop Common\RemoteComponents\UPI\UnifiedPluginInstallerAgent\UnifiedPluginInstallerAgent.exe'
        if (!(Test-Path -LiteralPath $upia -PathType Leaf)) { throw 'Install Adobe Creative Cloud Desktop and Photoshop 25.0+ before running this setup.' }
        if (Get-Process -Name 'Photoshop' -ErrorAction SilentlyContinue) { throw 'Close Photoshop before running setup. To add only weights later, use -OnlyWeights.' }
        if ($needsLocal) {
            $local = Read-SetupJson (Join-Path $packages 'local-edit.json')
            if ($local.id -cne 'com.local.photoshop.flux-local-edit' -or $local.name -cne 'com.local.photoshop.flux-local-edit_PS.ccx') { throw 'Invalid Local Edit package metadata.' }
            Assert-CcxPackage (Join-Path $packages $local.name) $local
        }
    }
    $status = Read-ComfyStatus
    if ($status -and !$runtime) {
        throw 'ComfyUI is already running. Rerun and select its existing installation folder; setup will not start a second copy.'
    }
    $cache = Join-Path $basePath 'downloads'
    if (!$runtime) {
        $archiveBytes = if ($PortableArchive) { 0 } else { [long]$catalog.portable.size }
        $engineBudget = $archiveBytes + [long]$catalog.portable.unpackedBudget
        if ([IO.Path]::GetPathRoot($basePath) -eq [IO.Path]::GetPathRoot($modelsPath)) { $engineBudget += $payload }
        Assert-FreeSpace $basePath $engineBudget
    }
    Assert-FreeSpace $modelsPath $payload
    if ((Read-Host 'Type YES to install the selected components') -cne 'YES') { throw 'Setup cancelled.' }
    $lock = [Threading.Mutex]::new($false, 'Local\LocalEdit-Windows-Setup')
    $held = $false
    try {
        try { $held = $lock.WaitOne(0) } catch [Threading.AbandonedMutexException] { $held = $true }
        if (!$held) { throw 'Another Local Edit setup is already running.' }
        if (!$runtime) { $runtime = Install-ComfyPortable $basePath $catalog.portable $cache $PortableArchive }
        Install-ModelPlan $plan $runtime $DownloadsFolder (Join-Path $PSScriptRoot 'convert_fill_fp8.py')
        $launcherSources = Join-Path $PSScriptRoot 'launcher'
        Save-ComfyLauncher $runtime $modelsPath $localData $launcherSources
        $status = Wait-ForComfy $localData
        Write-Host "ComfyUI $($status.system.comfyui_version) is listening on $script:LocalUrl."
        Assert-ComfyLoaders (Get-ComfyInfo) $selected
        if (!$OnlyWeights -and $needsLocal) { Install-AdobePackage (Join-Path $packages $local.name) $local $upia }
        if (!$OnlyWeights -and $needsLegacy) {
            $legacy = $catalog.legacy
            $legacyPath = Join-Path $cache $legacy.name
            Save-CheckedAsset $legacy.url $legacyPath $legacy.size $legacy.sha
            Install-AdobePackage $legacyPath $legacy $upia
        }
        Write-Host 'Setup completed. The selected workflows are visible to ComfyUI.'
        Write-Host 'Open Photoshop and find the installed panels in Plugins. Pick the model you installed and try 1 MP.'
        if ($needsLegacy) { Write-Host "To restart ComfyUI later for the original Flux2 Klein panel, use $localData\start-comfy.cmd." }
    } finally {
        if ($held) { $lock.ReleaseMutex() }
        $lock.Dispose()
    }
} catch {
    Write-Host "ERROR: $($_.Exception.Message)" -ForegroundColor Red
    exit 1
}
