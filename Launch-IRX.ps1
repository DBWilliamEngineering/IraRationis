# SPDX-License-Identifier: GPL-3.0-or-later
# Root launcher for Ira Rationis. Requires PowerShell 7 on Windows x64.
# Runs only locally supplied, trusted executables. IRX is not a sandbox.
# No downloads, elevation, execution-policy changes, or persistent environment changes.
#requires -Version 7.2
[CmdletBinding()]
param(
    [ValidateSet('Explore', 'Diagnostic', 'Strict', 'Validate')]
    [string]$Mode = 'Strict',
    [string]$TitlePath,
    [string]$IrxPath,
    [ValidateSet('series-x', 'series-s')]
    [string]$Console = 'series-x',
    [string]$BcPackTables = $env:IRX_BCPACK_EXACT_TABLES,
    [string]$MeshStencilDxil = $env:IRX_MESH_STENCIL_DXIL,
    [string]$MeshColorDxil = $env:IRX_MESH_COLOR_DXIL,
    [string]$DxcPath,
    [ValidateRange(1, 16384)]
    [int]$HostResourceBudgetMiB = 4096,
    [ValidateRange(1, 4096)]
    [int]$MaximumResourceMiB = 512,
    [switch]$NoMeshDiagnostics,
    [switch]$AllowIncompleteStorage,
    [switch]$Synchronous,
    [switch]$DetachedLists,
    [switch]$DirectComputeHost,
    [switch]$Build,
    [switch]$PrecompilePipelines,
    [switch]$SkipPreparationForComparison,
    [switch]$DisableRuntimeShaderTelemetry,
    [switch]$RuntimeShaderTrace,
    [switch]$DisableNativePipelineCache,
    [switch]$NoStatusWindow,
    [switch]$EnableGuardedPublication,
    [switch]$EnableGuestStoreGpu,
    [switch]$TraceMovieEndpoint,
    [switch]$PrepareOnly,
    [string[]]$PreviousPipelineInventory,
    [switch]$PreciseMovieMixerWait,
    [switch]$CompileExperimentalPixelStages,
    [switch]$CapturePipelineInventory,
    [switch]$ProfileGuestInstructions,
    [switch]$EnableClzeroBatching,
    [switch]$EnableResidentPageQueries,
    [switch]$DisableClzeroBatching,
    [switch]$DisableResidentPageQueries,
    [switch]$TraceMovieFrames,
    [switch]$AuditMovieMixerWait,
    [switch]$LocalAccount,
    [switch]$TestRuntimeAbi9681,
    [string]$ShaderArchive,
    [string]$PipelineCacheRoot,
    [ValidateRange(1,16)][int]$PipelineWorkers = 8,
    [switch]$RequirePipelineWarmup,
    [switch]$AllowIncompletePipelineDiscovery,
    [string]$RequiredPipelineManifest,
    [switch]$LiveOutput,
    [switch]$CaptureEvidence,
    [switch]$TextureAuthorityTrace,
    [switch]$TraceMedia,
    [switch]$AsyncAudio,
    [switch]$FullDependencyStallTrace,
    [switch]$ReuseScalarSegments,
    [switch]$DisableTextureGeometryCache,
    [switch]$DisableBatchBufferPublication,
    [switch]$DisableCompletedPrefixRetirement,
    [switch]$UnblockReviewedFixtures,
    [string]$ProcDumpPath
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
Write-Host '[IRX-R11-LAUNCHER] source parameters active.'
if (!$IsWindows -or [Runtime.InteropServices.RuntimeInformation]::ProcessArchitecture -ne 'X64') {
    throw 'Run this launcher using Windows x64 PowerShell 7.'
}
$root = $PSScriptRoot
if (!(Test-Path -LiteralPath (Join-Path $root 'IraRationis.slnx') -PathType Leaf)) {
    throw 'Place Launch-IRX.ps1 in the IraRationis repository root.'
}
if ($MaximumResourceMiB -gt $HostResourceBudgetMiB) {
    throw 'MaximumResourceMiB must not exceed HostResourceBudgetMiB.'
}
if ($Build -and $IrxPath) {
    throw '-Build uses the standard validation publish output. Omit -IrxPath.'
}

function Resolve-LocalFile([string]$Path, [string]$Label) {
    if ([string]::IsNullOrWhiteSpace($Path) -or !(Test-Path -LiteralPath $Path -PathType Leaf)) {
        throw "Missing $Label`: $Path"
    }
    return (Resolve-Path -LiteralPath $Path).Path
}

function Test-DxilFile([string]$Path) {
    if (!$Path -or !(Test-Path -LiteralPath $Path -PathType Leaf)) { return $false }
    $stream = [IO.File]::OpenRead($Path)
    try {
        $header = [byte[]]::new(4)
        return ($stream.Read($header, 0, 4) -eq 4 -and [Text.Encoding]::ASCII.GetString($header) -eq 'DXBC')
    }
    finally { $stream.Dispose() }
}

function Invoke-MeshCompile([string]$Compiler, [string]$Source, [string]$Profile, [string]$Destination) {
    $sourcePath = Resolve-LocalFile $Source 'mesh shader source'
    $temporary = "$Destination.$([Guid]::NewGuid().ToString('N')).tmp"
    try {
        & $Compiler -T $Profile -E main -O3 -Fo $temporary $sourcePath
        if ($LASTEXITCODE -ne 0 -or !(Test-DxilFile $temporary)) {
            throw "DXC failed to produce a DXBC/DXIL container for $Source."
        }
        Move-Item -LiteralPath $temporary -Destination $Destination -Force
    }
    finally { Remove-Item -LiteralPath $temporary -Force -ErrorAction SilentlyContinue }
}

function Confirm-BcPackTables([string]$Path) {
    $resolved = Resolve-LocalFile $Path 'BCPack exact table file'
    $bytes = [IO.File]::ReadAllBytes($resolved)
    if ($bytes.Length -ne 77982) { throw "BCPack table length is invalid: $resolved" }
    # Git blob identity hashes the header and contents, not just the file bytes.
    $prefix = [Text.Encoding]::ASCII.GetBytes("blob $($bytes.Length)" + [char]0)
    $sha = [Security.Cryptography.IncrementalHash]::CreateHash([Security.Cryptography.HashAlgorithmName]::SHA1)
    try {
        $sha.AppendData($prefix)
        $sha.AppendData($bytes)
        $actual = [Convert]::ToHexString($sha.GetHashAndReset())
    }
    finally { $sha.Dispose() }
    if ($actual -ne '1E548501764588B06E2ED47AA7FED263CD797F3B') {
        throw "BCPack Git blob identity mismatch: $resolved"
    }
    return $resolved
}

$previous = @{}
$settings = [ordered]@{}
function Set-LaunchVariable([string]$Name, [AllowNull()][string]$Value) {
    if (!$previous.ContainsKey($Name)) {
        $previous[$Name] = [Environment]::GetEnvironmentVariable($Name, 'Process')
    }
    if ($null -eq $Value -or $Value -eq '') {
        [Environment]::SetEnvironmentVariable($Name, $null, 'Process')
        $settings[$Name] = $null
    }
    else {
        [Environment]::SetEnvironmentVariable($Name, $Value, 'Process')
        $settings[$Name] = $Value
    }
}

# R06: one independent UI for all preparation children and the title. The launcher
# owns phase timing; all I/O is outside the guest process.
$statusRun = $null
$statusStart = [DateTimeOffset]::UtcNow
$statusTimings = [ordered]@{}
$statusResults = [ordered]@{}
$statusTerminal = 'Launcher stopped before title completion.'

function Publish-StartupStatus([string]$Kind, [string]$Phase, [string]$Detail,
    [string]$Stdout = '', [string]$Stderr = '') {
    if (!$statusRun) { return }
    $state = [ordered]@{
        kind = $Kind; phase = $Phase; detail = $Detail
        startedUtc = $statusStart.ToString('o'); mode = $Mode
        stdout = $Stdout; stderr = $Stderr
        results = $statusResults
        timings = (($statusTimings.GetEnumerator() | ForEach-Object { '{0} {1:F2}s' -f $_.Key,$_.Value }) -join ' | ')
    }
    $target = Join-Path $statusRun 'startup-status.json'
    $temporary = "$target.$PID.tmp"
    try {
        [IO.File]::WriteAllText($temporary, ($state | ConvertTo-Json -Depth 4 -Compress))
        [IO.File]::Move($temporary,$target,$true)
    }
    catch { Write-Warning "Startup status unavailable: $_" }
    finally { Remove-Item -LiteralPath $temporary -Force -ErrorAction SilentlyContinue }
}

function Invoke-IRXPreparation([string]$Kind, [string]$Phase, [string[]]$Arguments) {
    $stdout = Join-Path $statusRun "$Kind.stdout.log"
    $stderr = Join-Path $statusRun "$Kind.stderr.log"
    Publish-StartupStatus $Kind $Phase 'Preparing only the observed or supplied inventory.' $stdout $stderr
    Write-Host "$Phase | logs: $stdout"
    $watch = [Diagnostics.Stopwatch]::StartNew()
    $argumentLine = ($Arguments | ForEach-Object { '"' + $_ + '"' }) -join ' '
    $child = $null
    try {
        $child = Start-Process -FilePath $irx -ArgumentList $argumentLine -WorkingDirectory $root `
            -NoNewWindow -PassThru -RedirectStandardOutput $stdout -RedirectStandardError $stderr
        # A console progress path remains available even when the GUI cannot start.
        while (!$child.WaitForExit(1000)) {
            $recent = @(Get-Content -LiteralPath $stdout -Tail 8 -ErrorAction SilentlyContinue)
            $progressLine = $recent | Where-Object {
                $_ -match '^\[(shader-warm|shader-precompile|pipeline-warm|guest-pipeline-link)\]'
            } | Select-Object -Last 1
            if ($progressLine) {
                Write-Progress -Activity $Phase -Status $progressLine
            }
        }
        Write-Progress -Activity $Phase -Completed
        $exit = $child.ExitCode
    }
    finally {
        if ($child) { $child.Dispose() }
        $watch.Stop()
        $statusTimings[$Kind] = $watch.Elapsed.TotalSeconds
    }
    $tail = @(Get-Content -LiteralPath $stdout -Tail 16 -ErrorAction SilentlyContinue)
    $statusResults[$Kind] = (($tail | Where-Object {
        $_ -match '^\[shader-warm\] prepared=' -or $_ -match '^\[shader-precompile\] unique=' -or $_ -match '^\[pipeline-warm\] processed=' -or $_ -match '^\[guest-pipeline-link\] observed='
    } | Select-Object -Last 1) -join '')
    $tail | Select-Object -Last 6 | ForEach-Object { Write-Host $_ }
    if ($exit -ne 0) {
        Get-Content -LiteralPath $stderr -Tail 6 -ErrorAction SilentlyContinue | ForEach-Object { Write-Host $_ }
    }
    Write-Host ('[IRX-PHASE-TIMING] phase={0}; wallMs={1:F0}; exit={2}' -f $Kind,$watch.Elapsed.TotalMilliseconds,$exit)
    return $exit
}

Push-Location -LiteralPath $root
try {
    if ($PrepareOnly -and ($SkipPreparationForComparison -or $Mode -eq 'Validate')) {
        throw '-PrepareOnly requires an offline preparation phase.'
    }
    if ($PreviousPipelineInventory) {
        $PreviousPipelineInventory = @(foreach ($source in $PreviousPipelineInventory) {
            $resolved = (Resolve-Path -LiteralPath $source).Path
            if (!(Test-Path -LiteralPath (Join-Path $resolved 'guest-pipelines') -PathType Container)) {
                throw "-PreviousPipelineInventory must contain guest-pipelines: $resolved"
            }
            $resolved
        })
        if ($SkipPreparationForComparison) { throw 'Inventory preparation cannot be skipped.' }
    }
    if ($ProcDumpPath -and $LiveOutput) { throw '-ProcDumpPath requires redirected output (omit -LiveOutput).' }
    if ($ProcDumpPath) {
        $ProcDumpPath = Resolve-LocalFile $ProcDumpPath 'trusted local ProcDump executable'
    }
    $exploring = $Mode -in @('Explore', 'Diagnostic')
    $diagnostic = $Mode -eq 'Diagnostic'
    $capture = $diagnostic -or $CaptureEvidence
    if ($DisableRuntimeShaderTelemetry -and $RuntimeShaderTrace) {
        throw 'Choose either disabled or detailed runtime shader telemetry.'
    }
    if (($SkipPreparationForComparison -or $DisableNativePipelineCache -or $EnableClzeroBatching) -and !$exploring) {
        throw 'Comparison and experimental CLZERO options require Explore or Diagnostic mode.'
    }
    if ($LocalAccount) { Set-LaunchVariable 'IRX_RUNTIME_LOCAL_SERVICES' '1' }
    else { Set-LaunchVariable 'IRX_RUNTIME_LOCAL_SERVICES' $env:IRX_RUNTIME_LOCAL_SERVICES }
    if ($TestRuntimeAbi9681) { Set-LaunchVariable 'IRX_RUNTIME_TEST_ABI_9681' '1' }
    else { Set-LaunchVariable 'IRX_RUNTIME_TEST_ABI_9681' $env:IRX_RUNTIME_TEST_ABI_9681 }
    if ($TestRuntimeAbi9681 -and $env:IRX_RUNTIME_LOCAL_SERVICES -ne '1') {
        throw '-TestRuntimeAbi9681 requires local account services.'
    }
    # Check the runtime fingerprint before any expensive compiler work. The host
    # still independently validates the private export addresses at bind time.
    if ($env:IRX_RUNTIME_LOCAL_SERVICES -eq '1') {
        $runtimeDll = Join-Path ([Environment]::SystemDirectory) 'xgameruntime.dll'
        if (!(Test-Path -LiteralPath $runtimeDll -PathType Leaf)) {
            throw "Local runtime services unavailable: $runtimeDll"
        }
        $runtimeInfo = Get-Item -LiteralPath $runtimeDll
        if ($runtimeInfo.Length -gt 16MB) {
            throw 'Local runtime DLL exceeds the ABI policy diagnostic size limit.'
        }
        $runtimeFingerprint = (Get-FileHash -LiteralPath $runtimeDll -Algorithm SHA256).Hash
        $verifiedRuntime = '38D212D8FC4F2723E2D0CAD88A0A78144D0E0CED9BCCE4A83468E7E90C6E88DF'
        $candidateRuntime = '71D759205FB7991FE43B6C128D603DE2023DEF33C9399EDF3BEF5426F0010359'
        if ($runtimeFingerprint -eq $candidateRuntime) {
            if ($env:IRX_RUNTIME_TEST_ABI_9681 -ne '1') {
                throw 'Known experimental runtime 9681: explicit test configuration required before preparation.'
            }
            Write-Warning 'Runtime 9681 private ABI remains unverified; host validation still required.'
        }
        elseif ($runtimeFingerprint -ne $verifiedRuntime) {
            throw "Unsupported local runtime fingerprint: $runtimeFingerprint"
        }
        Write-Host "[IRX-RUNTIME-PREFLIGHT] fingerprint=$runtimeFingerprint"
    }
    if (($EnableClzeroBatching -and $DisableClzeroBatching) -or
        ($EnableResidentPageQueries -and $DisableResidentPageQueries)) {
        throw 'Conflicting guest instruction optimization switches.'
    }
    # Preserve the measured fast path in exploratory runs. Strict remains opt-in prohibited.
    if ($exploring) {
        if (!$PSBoundParameters.ContainsKey('EnableClzeroBatching')) {
            $EnableClzeroBatching = !$DisableClzeroBatching
        }
        if (!$PSBoundParameters.ContainsKey('EnableResidentPageQueries')) {
            $EnableResidentPageQueries = !$DisableResidentPageQueries
        }
    }
    Write-Host "[IRX-EXECUTION] clzeroBatching=$EnableClzeroBatching; residentPageQueries=$EnableResidentPageQueries; instructionProfile=$ProfileGuestInstructions"
    Set-LaunchVariable 'IRX_VEH_PROFILE' $(if ($ProfileGuestInstructions) { '1' } else { '0' })
    Set-LaunchVariable 'IRX_VEH_BATCH_CLZERO' $(if ($EnableClzeroBatching) { '1' } else { '0' })
    if ($EnableResidentPageQueries -and !$exploring) {
        throw 'Experimental resident-page queries require Explore or Diagnostic mode.'
    }
    Set-LaunchVariable 'IRX_VEH_RESIDENT_PAGE_QUERY' $(if ($EnableResidentPageQueries) { '1' } else { '0' })
    $mesh = $Mode -ne 'Strict' -and !$NoMeshDiagnostics
    $defaultIrx = Join-Path $root 'artifacts/validation/component-checks/host/irx.exe'
    if (!$IrxPath) { $IrxPath = $defaultIrx }
    if ($TitlePath) { $TitlePath = Resolve-LocalFile $TitlePath 'trusted title executable' }
    if ($TitlePath -and [IO.Path]::GetExtension($TitlePath) -ine '.exe') {
        throw '-TitlePath must point to an executable.'
    }

    if (!$BcPackTables) {
        $candidate = Join-Path $root 'artifacts/dependencies/bcpack-tables.bin'
        if (Test-Path -LiteralPath $candidate -PathType Leaf) { $BcPackTables = $candidate }
    }
    if ($BcPackTables) { $BcPackTables = Confirm-BcPackTables $BcPackTables }
    elseif ($exploring -and !$AllowIncompleteStorage) {
        throw 'Supply -BcPackTables <reviewed local bcpack-tables.bin> or set IRX_BCPACK_EXACT_TABLES. Use -AllowIncompleteStorage only for explicit fallback testing.'
    }
    Set-LaunchVariable 'IRX_BCPACK_EXACT_TABLES' $BcPackTables

    if ($DxcPath) {
        $DxcPath = Resolve-LocalFile $DxcPath 'trusted DXC executable'
        if ([IO.Path]::GetFileName($DxcPath) -ine 'dxc.exe') { throw '-DxcPath must name dxc.exe.' }
    }
    Set-LaunchVariable 'IRX_TRUSTED_DXC_PATH' $DxcPath

    if ($mesh) {
        $meshDirectory = Join-Path $root 'artifacts/shaders/mesh'
        if (!$MeshStencilDxil) { $MeshStencilDxil = Join-Path $meshDirectory 'MeshStencilProjection.dxil' }
        if (!$MeshColorDxil) { $MeshColorDxil = Join-Path $meshDirectory 'MeshDecorationColorProbe.dxil' }
        if ($DxcPath) {
            $compiler = $DxcPath
            New-Item -ItemType Directory -Path $meshDirectory -Force | Out-Null
            $MeshStencilDxil = Join-Path $meshDirectory 'MeshStencilProjection.dxil'
            $MeshColorDxil = Join-Path $meshDirectory 'MeshDecorationColorProbe.dxil'
            Invoke-MeshCompile $compiler 'IraRationis.Shaders/Mesh/MeshStencilProjection.hlsl' 'ms_6_5' $MeshStencilDxil
            Invoke-MeshCompile $compiler 'IraRationis.Shaders/Mesh/MeshDecorationColorProbe.hlsl' 'ps_6_5' $MeshColorDxil
        }
        if (!(Test-DxilFile $MeshStencilDxil) -or !(Test-DxilFile $MeshColorDxil)) {
            throw 'Mesh DXIL missing or invalid. Supply -MeshStencilDxil and -MeshColorDxil, compile with -DxcPath <trusted dxc.exe>, or explicitly use -NoMeshDiagnostics.'
        }
        $MeshStencilDxil = Resolve-LocalFile $MeshStencilDxil 'mesh stencil DXIL'
        $MeshColorDxil = Resolve-LocalFile $MeshColorDxil 'mesh color DXIL'
    }
    # Validation stays strict and exercises the mesh probe when selected.
    Set-LaunchVariable 'IRX_ALLOW_INCOMPLETE_RENDERING' '0'
    Set-LaunchVariable 'IRX_PROBE_MESH_STENCIL' $(if ($mesh) { '1' } else { '0' })
    Set-LaunchVariable 'IRX_PROBE_MESH_COLOR' $(if ($mesh) { '1' } else { '0' })
    if ($mesh) {
        Set-LaunchVariable 'IRX_MESH_STENCIL_DXIL' $MeshStencilDxil
        Set-LaunchVariable 'IRX_MESH_COLOR_DXIL' $MeshColorDxil
    }
    Set-LaunchVariable 'IRX_DECORATION_DIAGNOSTICS' '0'
    Set-LaunchVariable 'IRX_RUNTIME_PCM_DIAGNOSTIC_PLAYBACK' '0'
    Set-LaunchVariable 'IRX_RUNTIME_PCM_MONITOR_STREAM' $null
    Set-LaunchVariable 'IRX_PROBE_INDEXED_UI_UNOCCLUDED' '0'
    Set-LaunchVariable 'IRX_ASYNC_XAPU_COMMANDS' '0'
    Set-LaunchVariable 'IRX_TRACE_FULL_DEPENDENCY_STALLS' '0'
    Set-LaunchVariable 'IRX_REUSE_STATE_ONLY_MEMORY_SEGMENTS' '0'
    Set-LaunchVariable 'IRX_ASYNC_QUEUE_SCHEDULING' $(if ($Synchronous) { '0' } else { '1' })
    if ($DetachedLists -and $Synchronous) { throw '-DetachedLists requires asynchronous GPU scheduling.' }
    Set-LaunchVariable 'IRX_DETACH_QUEUED_LISTS' $(if ($DetachedLists) { '1' } else { '0' })
    Set-LaunchVariable 'IRX_DIRECT_COMPUTE_HOST' $(if ($DirectComputeHost) { '1' } else { '0' })
    Set-LaunchVariable 'IRX_HOST_RESOURCE_BUDGET_MIB' ([string]$HostResourceBudgetMiB)
    Set-LaunchVariable 'IRX_HOST_MAX_RESOURCE_MIB' ([string]$MaximumResourceMiB)
    foreach ($name in @('IRX_COMPUTE_CAPTURE_DIR','IRX_DRAW_CAPTURE_DIR','IRX_PIPELINE_INVENTORY_DIR')) {
        Set-LaunchVariable $name $null
    }
    foreach ($name in @('IRX_TRACE_COLOR_FLOW','IRX_R31_INPUT_COLOR_TRACE','IRX_PREVIEW_COMPLETED_DRAW',
        'IRX_PREVIEW_WINDOW','IRX_TEXTURE_BACKING_TRACE','IRX_TRACE_ALL_GRAPHICS_REFUSALS',
        'IRX_COMPUTE_INSTRUCTION_TRACE','IRX_TRACE_COMMAND_DEPENDENCIES','IRX_SHADER_WORK_TRACE',
        'IRX_MOVIE_AUDIO_TRACE','IRX_MOVIE_FRAME_TRACE','IRX_MOVIE_ENDPOINT_TRACE','IRX_AUDIO_TRACE')) {
        Set-LaunchVariable $name '0'
    }
    Set-LaunchVariable 'IRX_REQUIRED_PSO_MANIFEST' $null
    Set-LaunchVariable 'IRX_REQUIRED_PSO_MANIFEST_SHA256' $null
    if ($Build -or $Mode -eq 'Validate') {
        $validate = Resolve-LocalFile 'scripts/Invoke-Validation.ps1' 'validation runner'
        & $validate -UnblockReviewedFixtures:$UnblockReviewedFixtures
        if ($Mode -eq 'Validate') { return }
    }
    $irx = Resolve-LocalFile $IrxPath 'published irx.exe (run -Mode Validate or -Build first)'
    # Normal launches are fail-closed. Discovery is an explicit development mode,
    # not a production readiness assertion. Validate already returned above.
    if ($AllowIncompletePipelineDiscovery -and ($Mode -eq 'Strict' -or $RequirePipelineWarmup)) {
        throw 'Incomplete pipeline discovery is allowed only in Explore or Diagnostic mode, without -RequirePipelineWarmup.'
    }
    if (!$AllowIncompletePipelineDiscovery -and $Mode -ne 'Strict') {
        throw 'Explore/Diagnostic permit omitted rendering. Select -Mode Strict for gameplay or explicitly use -AllowIncompletePipelineDiscovery.'
    }
    $RequirePipelineWarmup = !$AllowIncompletePipelineDiscovery
    if ($SkipPreparationForComparison -and ($RequirePipelineWarmup -or $RequiredPipelineManifest)) {
        throw 'Cannot skip preparation with a required pipeline manifest or strict readiness barrier.'
    }
    if ($DisableNativePipelineCache -and $RequirePipelineWarmup) {
        throw 'Cannot disable the native cache with strict readiness.'
    }
    $PrecompilePipelines = !$SkipPreparationForComparison
    if (!$ShaderArchive -and $TitlePath) {
        $candidate = Join-Path (Split-Path -Parent $TitlePath) 'shaders.rpf'
        if (Test-Path -LiteralPath $candidate -PathType Leaf) { $ShaderArchive = $candidate }
    }
    if ($RequirePipelineWarmup -and !$ShaderArchive) {
        throw 'Strict startup requires -ShaderArchive or an adjacent shaders.rpf beside -TitlePath.'
    }
    if ($RequiredPipelineManifest) {
        $RequiredPipelineManifest = Resolve-LocalFile $RequiredPipelineManifest 'required host PSO manifest'
        $manifestDigest = (Get-FileHash -LiteralPath $RequiredPipelineManifest -Algorithm SHA256).Hash
    }
    $run = Join-Path $root ('artifacts/validation/launch-' + (Get-Date -Format 'yyyyMMdd-HHmmss-fff') + "-$PID")
    New-Item -ItemType Directory -Path $run -ErrorAction Stop | Out-Null
    $statusRun = $run
    $statusStart = [DateTimeOffset]::UtcNow
    Publish-StartupStatus 'starting' 'IRX startup' 'Initializing preparation.'
    if (!$NoStatusWindow) {
        try {
            $statusScript = Resolve-LocalFile 'IRX-PreparationStatus-R11.ps1' 'startup status workbench'
            $statusArguments = '-NoLogo -NoProfile -STA -File "{0}" -SessionDirectory "{1}" -ParentPid {2}' -f $statusScript,$run,$PID
            $statusReady = Join-Path $run 'status.ready.json'
            $statusProcess = Start-Process -FilePath (Join-Path $PSHOME 'pwsh.exe') -ArgumentList $statusArguments `
                -WindowStyle Normal -PassThru -RedirectStandardOutput (Join-Path $run 'status.stdout.log') `
                -RedirectStandardError (Join-Path $run 'status.stderr.log')
            try {
                $statusWatch = [Diagnostics.Stopwatch]::StartNew()
                while (!$statusProcess.HasExited -and !(Test-Path -LiteralPath $statusReady) -and $statusWatch.Elapsed.TotalSeconds -lt 8) {
                    Start-Sleep -Milliseconds 100
                }
                if (Test-Path -LiteralPath $statusReady) {
                    Write-Host "IRX status window acknowledged: $statusReady"
                }
                else {
                    Write-Warning "Status window did not acknowledge display. Console progress remains available. Inspect $run/status.stderr.log."
                }
            }
            finally { $statusProcess.Dispose() }
        }
        catch { Write-Warning "Independent status workbench unavailable: $_" }
    }
    if (!$PipelineCacheRoot) {
        $PipelineCacheRoot = Join-Path $env:LOCALAPPDATA 'IraRationis/cache'
    }
    $PipelineCacheRoot = [IO.Path]::GetFullPath($PipelineCacheRoot)
    New-Item -ItemType Directory -Path $PipelineCacheRoot -Force | Out-Null
    Set-LaunchVariable 'IRX_SHADER_WORK_CACHE_ROOT' $PipelineCacheRoot
    Set-LaunchVariable 'IRX_HOST_SHADER_CACHE_DIR' (Join-Path $PipelineCacheRoot 'host-shaders-v1')
    Set-LaunchVariable 'IRX_HOST_SHADER_DISK_CACHE' '1'
    if ($EnableGuestStoreGpu -and $RequirePipelineWarmup) { throw '-EnableGuestStoreGpu is an exploratory CPU-coherent GPU bridge, not a strict readiness certificate.' }
    Set-LaunchVariable 'IRX_GUEST_STORE_GPU' $(if ($EnableGuestStoreGpu) { '1' } else { '0' })
    Set-LaunchVariable 'IRX_NATIVE_PSO_CACHE' '1'
    Set-LaunchVariable 'IRX_SHADER_COMPILER_WORKERS' ([string]$PipelineWorkers)
    # Preparation progress is already emitted by batch counters. No per-parser scopes.
    Set-LaunchVariable 'IRX_SHADER_WORK_TRACE' '0'
    Set-LaunchVariable 'IRX_STARTUP_STATUS_WINDOW' '0'
    Set-LaunchVariable 'IRX_OFFLINE_PIXEL_DIAGNOSTICS' $(if ($CompileExperimentalPixelStages) { '1' } else { '0' })
    Set-LaunchVariable 'IRX_ENABLE_EXPERIMENTAL_NATIVE_PIXEL_LOWERING' $(if ($CompileExperimentalPixelStages) { '1' } else { '0' })
    if ($PrecompilePipelines) {
        # Prewarm existing host shader variants (including state-dependent ones).
        Write-Host 'IRX phase 1/3: preparing built-in production host shader sources.'
        $hostShaderCode = Invoke-IRXPreparation 'host' 'Phase 1/3: Host shader preparation' @('shader-warm',(Join-Path $PipelineCacheRoot 'host-shaders-v1'))
        if ($hostShaderCode -eq 130) { throw 'Host shader warm-up cancelled.' }
        if ($hostShaderCode -ne 0) {
            if ($RequirePipelineWarmup) { throw "Host shader preparation failed: $hostShaderCode" }
            Write-Warning "Host shader preparation incomplete: $hostShaderCode"
        }
        $corpusInputs = @()
        if ($ShaderArchive) {
            $corpusInputs += (Resolve-Path -LiteralPath $ShaderArchive -ErrorAction Stop).Path
        }
        $replayInventory = $null
        if ($PreviousPipelineInventory) {
            $replayInventory = $PreviousPipelineInventory[0]
            if ($PreviousPipelineInventory.Count -gt 1) {
                $replayInventory = Join-Path $run 'merged-pipeline-inventory'
                $mergeArguments = @('pipeline-corpus-merge', $replayInventory) + $PreviousPipelineInventory
                $mergeCode = Invoke-IRXPreparation 'merge' 'Merging verified guest replay corpus' $mergeArguments
                if ($mergeCode -eq 130) { throw 'Pipeline corpus merge cancelled.' }
                if ($mergeCode -ne 0) { throw "Pipeline corpus merge failed: $mergeCode" }
            }
            $corpusInputs += $replayInventory
        }
        if ($corpusInputs.Count -gt 0) {
            $report = Join-Path $run 'shader-precompile.tsv'
            $corpusArguments = @('shader-precompile', $corpusInputs[0], $PipelineCacheRoot, $report)
            if ($corpusInputs.Count -gt 1) {
                $corpusArguments += @($corpusInputs | Select-Object -Skip 1)
            }
            Write-Host 'IRX phase 2/3: preparing deduplicated archive and captured shader corpus.'
            $shaderCode = Invoke-IRXPreparation 'corpus' 'Phase 2/3: Guest shader translation' $corpusArguments
            if ($shaderCode -eq 130) { throw 'Shader precompilation cancelled.' }
            if ($replayInventory) {
                $linkArguments = @('guest-pipeline-link', $replayInventory, $report, '--native-raster')
                if ($EnableGuestStoreGpu) { $linkArguments += '--native-stores' }
                $linkCode = Invoke-IRXPreparation 'link' 'Guest pipeline dependency and native compute/raster PSO preparation' $linkArguments
                if ($linkCode -eq 130) { throw 'Guest pipeline dependency verification cancelled.' }
                if ($linkCode -ne 0) {
                    Write-Warning "Captured pipeline dependencies incomplete: $linkCode. See $run."
                    if ($RequirePipelineWarmup) { throw 'Required captured inventory did not pass dependency preparation.' }
                }
            }
            if ($shaderCode -ne 0) {
                if ($RequirePipelineWarmup) { throw "Shader preparation failed: $shaderCode" }
                Write-Warning "Shader preparation incomplete: $shaderCode. See $report."
            }
        }
        if ($RequirePipelineWarmup -and !$RequiredPipelineManifest) {
            throw 'Strict startup requires -RequiredPipelineManifest <authoritative required host PSO set>. Observed recipes alone do not prove complete title coverage.'
        }
        Write-Host 'IRX phase 3/3: creating native compute, graphics and mesh PSOs.'
        $warmArguments = @('pipeline-warm')
        if ($RequiredPipelineManifest) { $warmArguments += $RequiredPipelineManifest }
        $warmCode = Invoke-IRXPreparation 'pso' 'Phase 3/3: Known host recipe preparation' $warmArguments
        if ($warmCode -eq 130) { throw 'Pipeline warm-up cancelled.' }
        if ($warmCode -ne 0) {
            if ($RequirePipelineWarmup) { throw "Native pipeline warm-up failed or has no inventory: $warmCode" }
            Write-Warning "Native warm-up incomplete ($warmCode). Title launch will capture additional locally admitted recipes."
        }
        if ($RequirePipelineWarmup) {
            if ((Get-FileHash -LiteralPath $RequiredPipelineManifest -Algorithm SHA256).Hash -ne $manifestDigest) {
                throw 'Required pipeline manifest changed during warm-up.'
            }
            Set-LaunchVariable 'IRX_REQUIRED_PSO_MANIFEST' $RequiredPipelineManifest
            Set-LaunchVariable 'IRX_REQUIRED_PSO_MANIFEST_SHA256' $manifestDigest
            Write-Host 'IRX: supplied corpus and required native PSO set passed. GPU semantic correctness is not asserted.'
        }
        else {
            Write-Warning 'IRX: DISCOVERY ONLY. Native execution can encounter unknown pipelines; gameplay readiness has not been established.'
        }
    }
    if ($PrepareOnly) {
        $statusTerminal = 'Offline preparation ended. Review readiness counts; no title was launched.'
        Write-Host $statusTerminal
        return
    }
    Set-LaunchVariable 'IRX_OFFLINE_PIXEL_DIAGNOSTICS' '0'
    Set-LaunchVariable 'IRX_ENABLE_EXPERIMENTAL_NATIVE_PIXEL_LOWERING' '0'
    $native = Resolve-LocalFile (Join-Path (Split-Path -Parent $irx) 'irx-native.dll') 'native IRX support DLL'

    if ($SkipPreparationForComparison) {
        Write-Warning 'DISCOVERY ONLY: preparation omitted for controlled performance comparison.'
    }
    Set-LaunchVariable 'IRX_ALLOW_INCOMPLETE_RENDERING' $(if ($exploring) { '1' } else { '0' })
    foreach ($name in @('IRX_PROBE_MESH_STENCIL','IRX_PROBE_MESH_COLOR','IRX_DECORATION_DIAGNOSTICS')) {
        Set-LaunchVariable $name $(if ($mesh) { '1' } else { '0' })
    }
    if ($mesh) {
        Set-LaunchVariable 'IRX_MESH_STENCIL_DXIL' $MeshStencilDxil
        Set-LaunchVariable 'IRX_MESH_COLOR_DXIL' $MeshColorDxil
    }
    foreach ($name in @('IRX_ENABLE_NATIVE_BUFFER_INITIALIZATION','IRX_CACHED_COMPUTE_PIPELINES',
        'IRX_ORDERED_TEXTURE_UPLOADS','IRX_BATCH_TEXTURE_UPLOADS','IRX_ORDERED_LUT_DISPATCH',
        'IRX_RUNTIME_UTILITY_POOL','IRX_SKIP_EMPTY_DRAW_SEGMENTS','IRX_RECTANGLE_UPLOAD_RECYCLE',
        'IRX_RECTANGLE_UPLOAD_PAGES','IRX_STARTUP_STATUS_WINDOW',
        'IRX_PRESENT_SWAPCHAIN','IRX_AUDIO_MIXER_SCHEDULING','IRX_AUDIO_ENDPOINT_SCHEDULING',
        'IRX_BINK_WORKER_SCHEDULING')) {
        Set-LaunchVariable $name '1'
    }
    Set-LaunchVariable 'IRX_PRESENT_HEADLESS' '0'
    # Full compute captures remain available; ordinary runs use sampled success logs.
    Set-LaunchVariable 'IRX_SAMPLE_GRAPHICS_LOGS' $(if ($diagnostic) { '0' } else { '1' })
    Set-LaunchVariable 'IRX_SOURCE_LIST_SAMPLING' $(if ($diagnostic) { '0' } else { '1' })
    Set-LaunchVariable 'IRX_COMPACT_COMPUTE_EVIDENCE' $(if ($diagnostic -or $capture) { '0' } else { '1' })
    Set-LaunchVariable 'IRX_DISABLE_TEXTURE_GEOMETRY_CACHE' $(if ($DisableTextureGeometryCache) { '1' } else { '0' })
    Set-LaunchVariable 'IRX_BATCH_BUFFER_PUBLICATION' $(if ($DisableBatchBufferPublication) { '0' } else { '1' })
    Set-LaunchVariable 'IRX_RETIRE_COMPLETED_QUEUE_PREFIX' $(if ($DisableCompletedPrefixRetirement) { '0' } else { '1' })
    if ($FullDependencyStallTrace) {
        Set-LaunchVariable 'IRX_TRACE_COMMAND_DEPENDENCIES' '1'
        Set-LaunchVariable 'IRX_TRACE_FULL_DEPENDENCY_STALLS' '1'
    }
    if ($ReuseScalarSegments) {
        Set-LaunchVariable 'IRX_REUSE_STATE_ONLY_MEMORY_SEGMENTS' '1'
    }
    if ($AsyncAudio) {
        if (!$exploring) { throw 'Experimental asynchronous XApu requires Explore or Diagnostic mode.' }
        Set-LaunchVariable 'IRX_ASYNC_XAPU_COMMANDS' '1'
        Write-Warning 'Experimental XApu command worker: buffers must remain valid through result completion.'
    }
    if ($TraceMedia) {
        foreach ($name in @('IRX_MOVIE_AUDIO_TRACE','IRX_MOVIE_FRAME_TRACE','IRX_MOVIE_ENDPOINT_TRACE','IRX_AUDIO_TRACE')) {
            Set-LaunchVariable $name '1'
        }
    }
    # Never enable raw voice monitoring or full graphics tracing implicitly.
    if ($TextureAuthorityTrace) {
        Set-LaunchVariable 'IRX_TEXTURE_BACKING_TRACE' '1'
        Set-LaunchVariable 'IRX_TRACE_COMMAND_DEPENDENCIES' '1'
    }
    if ($diagnostic) {
        foreach ($name in @('IRX_TRACE_COMMAND_DEPENDENCIES','IRX_MOVIE_AUDIO_TRACE',
            'IRX_MOVIE_FRAME_TRACE','IRX_MOVIE_ENDPOINT_TRACE','IRX_AUDIO_TRACE','IRX_SHADER_WORK_TRACE')) {
            Set-LaunchVariable $name '1'
        }
    }
    if ($capture) {
        foreach ($pair in @(@('IRX_COMPUTE_CAPTURE_DIR','compute-captures'),
            @('IRX_DRAW_CAPTURE_DIR','draw-captures'),@('IRX_PIPELINE_INVENTORY_DIR','pipeline-inventory'))) {
            $directory = Join-Path $run $pair[1]
            New-Item -ItemType Directory -Path $directory -Force | Out-Null
            Set-LaunchVariable $pair[0] $directory
        }
    }
    if ($PreciseMovieMixerWait) {
        if (!$exploring) { throw 'Precise movie mixer wait comparison requires Explore or Diagnostic mode.' }
        Set-LaunchVariable 'IRX_MOVIE_MIXER_WAIT_AUDIT' '1'
        Set-LaunchVariable 'IRX_PRECISE_MOVIE_MIXER_WAIT' '1'
        Set-LaunchVariable 'IRX_MOVIE_AUDIO_TRACE' '1'
    }
    else {
        Set-LaunchVariable 'IRX_MOVIE_MIXER_WAIT_AUDIT' '0'
        Set-LaunchVariable 'IRX_PRECISE_MOVIE_MIXER_WAIT' '0'
    }
    # Select the existing resident-store path explicitly; retain checked kernel fallback.
    Set-LaunchVariable 'IRX_GUARDED_MEMORY_PUBLICATION' $(if ($EnableGuardedPublication) { '1' } else { '0' })
    Set-LaunchVariable 'IRX_MANAGED_PUBLICATION' '0'
    if ($TraceMovieFrames) {
        Set-LaunchVariable 'IRX_MOVIE_AUDIO_TRACE' '1'
        Set-LaunchVariable 'IRX_MOVIE_FRAME_TRACE' '1'
    }
    if ($AuditMovieMixerWait) {
        if (!$exploring) { throw 'Movie mixer wait audit requires Explore or Diagnostic mode.' }
        Set-LaunchVariable 'IRX_MOVIE_MIXER_WAIT_AUDIT' '1'
        Set-LaunchVariable 'IRX_MOVIE_AUDIO_TRACE' '1'
    }
    if ($TraceMovieEndpoint) {
        Set-LaunchVariable 'IRX_MOVIE_AUDIO_TRACE' '1'
        Set-LaunchVariable 'IRX_MOVIE_ENDPOINT_TRACE' '1'
    }
    # Runtime aggregate reporting is separate from offline batch progress.
    Set-LaunchVariable 'IRX_STARTUP_STATUS_WINDOW' '0'
    Set-LaunchVariable 'IRX_SHADER_WORK_TRACE' $(if ($DisableRuntimeShaderTelemetry) { '0' } elseif ($RuntimeShaderTrace -or $diagnostic) { '1' } else { 'aggregate' })
    if ($DisableNativePipelineCache) { Set-LaunchVariable 'IRX_NATIVE_PSO_CACHE' '0' }
    if ($CapturePipelineInventory -and !$capture) {
        $directory = Join-Path $run 'pipeline-inventory'
        New-Item -ItemType Directory -Path $directory -ErrorAction Stop | Out-Null
        Set-LaunchVariable 'IRX_PIPELINE_INVENTORY_DIR' $directory
    }
    $arguments = @('run','--console',$Console,'--unimplemented','trap')
    if ($TitlePath) { $arguments += $TitlePath }
    $revision = $null
    $dirty = $null
    if (Get-Command git.exe -ErrorAction SilentlyContinue) {
        $revision = (& git.exe rev-parse HEAD 2>$null | Select-Object -First 1)
        $dirty = [bool](@(& git.exe status --porcelain --untracked-files=no 2>$null).Count)
    }
    $manifest = [ordered]@{
        startedUtc = [DateTime]::UtcNow.ToString('o'); mode = $Mode; revision = $revision
        trackedWorktreeDirty = $dirty; executable = $irx; executableSha256 = (Get-FileHash -LiteralPath $irx -Algorithm SHA256).Hash
        nativeDllSha256 = (Get-FileHash -LiteralPath $native -Algorithm SHA256).Hash
        executableLastWriteUtc = (Get-Item -LiteralPath $irx).LastWriteTimeUtc.ToString('o')
        arguments = $arguments; settings = $settings; liveOutput = [bool]$LiveOutput
        preparationWallSeconds = $statusTimings
        preparationResults = $statusResults
        launcherVersion = 'R11'
        skipPreparationForComparison = [bool]$SkipPreparationForComparison
        runtimeShaderTelemetry = $env:IRX_SHADER_WORK_TRACE
        note = 'Revision identifies the working tree, not proof that the executable was built from it. Unmanaged IRX settings not listed here are inherited.'
    }
    $manifestPath = Join-Path $run 'launch.json'
    $manifest | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $manifestPath -Encoding utf8
    Write-Host "IRX $Mode | $Console | logs: $run"
    if ($Synchronous) {
        Write-Warning 'Synchronous comparison mode can block the guest submitter before another queue can publish a dependency. Do not use it for integrated progression.'
    }
    if ($exploring) { Write-Warning 'Exploratory mode permits explicitly omitted graphics work; rendered output may be incomplete.' }
    if (!$Build) { Write-Host 'Using existing published binaries. Use -Build to rebuild and validate before launch.' }

    $runtimeStdout = if ($LiveOutput) { Join-Path $run 'title.log' } else { Join-Path $run 'stdout.log' }
    $runtimeStderr = if ($LiveOutput) { '' } else { Join-Path $run 'stderr.log' }
    Publish-StartupStatus 'runtime' 'Title execution' 'Runtime compilation and synchronization are measured separately.' $runtimeStdout $runtimeStderr
    $runtimeWatch = [Diagnostics.Stopwatch]::StartNew()
    if ($LiveOutput) {
        $log = Join-Path $run 'title.log'
        $savedPreference = $ErrorActionPreference
        try {
            $ErrorActionPreference = 'Continue'
            & $irx @arguments 2>&1 | ForEach-Object { $_.ToString() } | Tee-Object -FilePath $log
            $code = $LASTEXITCODE
        }
        finally { $ErrorActionPreference = $savedPreference }
    }
    else {
        # Direct OS stream redirection: no per-line PowerShell objects or console rendering.
        # Windows paths cannot contain a double quote; a file path is not a shell command.
        $argumentLine = ($arguments | ForEach-Object { '"' + $_ + '"' }) -join ' '
        if (!$ProcDumpPath) {
            $process = Start-Process -FilePath $irx -ArgumentList $argumentLine -WorkingDirectory $root `
                -NoNewWindow -PassThru -Wait -RedirectStandardOutput (Join-Path $run 'stdout.log') `
                -RedirectStandardError (Join-Path $run 'stderr.log')
            $code = $process.ExitCode
            $process.Dispose()
        }
        else {
            $process = Start-Process -FilePath $irx -ArgumentList $argumentLine -WorkingDirectory $root `
                -NoNewWindow -PassThru -RedirectStandardOutput (Join-Path $run 'stdout.log') `
                -RedirectStandardError (Join-Path $run 'stderr.log')
            $monitor = $null
            try {
                $manifest['processId'] = $process.Id
                $manifest['crashMonitorRequested'] = [bool]$ProcDumpPath
                if ($ProcDumpPath) {
                    $dumpDirectory = Join-Path $run 'crash-dumps'
                    New-Item -ItemType Directory -Path $dumpDirectory -ErrorAction Stop | Out-Null
                    try {
                        if ($process.HasExited) { throw 'Target exited before ProcDump attachment.' }
                        # Exact title PID; never monitor a component-check executable by name.
                        $monitorArgs = '-accepteula -ma -e {0} "{1}"' -f $process.Id, $dumpDirectory
                        $monitor = Start-Process -FilePath $ProcDumpPath -ArgumentList $monitorArgs `
                            -NoNewWindow -PassThru -RedirectStandardOutput (Join-Path $run 'procdump.stdout.log') `
                            -RedirectStandardError (Join-Path $run 'procdump.stderr.log')
                        $manifest['crashMonitorPid'] = $monitor.Id
                        $manifest['crashMonitorStatus'] = 'started; attachment not yet verified'
                    }
                    catch {
                        $manifest['crashMonitorStatus'] = $_.Exception.Message
                        Write-Warning "Crash monitor unavailable: $_"
                    }
                }
                $manifest | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $manifestPath -Encoding utf8
                $process.WaitForExit()
                $code = $process.ExitCode
                if ($monitor) {
                    if ($monitor.WaitForExit(120000)) {
                        $manifest['crashMonitorExitCode'] = $monitor.ExitCode
                        $manifest['crashMonitorStatus'] = 'exited; inspect monitor logs and dump inventory'
                    }
                    else {
                        $manifest['crashMonitorStatus'] = 'still running after target exit; inspect monitor logs'
                        Write-Warning 'ProcDump is still running; it has not been terminated.'
                    }
                }
                if ($ProcDumpPath) {
                    $manifest['crashDumps'] = @(Get-ChildItem -LiteralPath $dumpDirectory -Filter '*.dmp' -File |
                        ForEach-Object { @{ name = $_.Name; bytes = $_.Length } })
                }
            }
            finally {
                if ($monitor) { $monitor.Dispose() }
                $process.Dispose()
            }
        }
    }
    $runtimeWatch.Stop()
    $manifest['runtimeWallSeconds'] = $runtimeWatch.Elapsed.TotalSeconds
    $statusTerminal = ('Title exited: {0} (0x{1:X8})' -f $code, ([int]$code))
    $manifest['endedUtc'] = [DateTime]::UtcNow.ToString('o')
    $manifest['exitCode'] = $code
    $manifest | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $manifestPath -Encoding utf8
    Write-Host ('IRX exit: {0} (0x{1:X8}) | {2}' -f $code, ([int]$code), $run)
    if ($code -ne 0) { throw "IRX exited with code $code. Review $run." }
}
finally {
    if ($statusRun) { Publish-StartupStatus 'done' 'Session ended' $statusTerminal }
    foreach ($name in $previous.Keys) {
        [Environment]::SetEnvironmentVariable($name, $previous[$name], 'Process')
    }
    Pop-Location
}
