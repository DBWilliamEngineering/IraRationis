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

Push-Location -LiteralPath $root
try {
    if ($ProcDumpPath -and $LiveOutput) { throw '-ProcDumpPath requires redirected output (omit -LiveOutput).' }
    if ($ProcDumpPath) {
        $ProcDumpPath = Resolve-LocalFile $ProcDumpPath 'trusted local ProcDump executable'
    }
    $exploring = $Mode -in @('Explore', 'Diagnostic')
    $diagnostic = $Mode -eq 'Diagnostic'
    $capture = $diagnostic -or $CaptureEvidence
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

    if ($mesh) {
        $meshDirectory = Join-Path $root 'artifacts/shaders/mesh'
        if (!$MeshStencilDxil) { $MeshStencilDxil = Join-Path $meshDirectory 'MeshStencilProjection.dxil' }
        if (!$MeshColorDxil) { $MeshColorDxil = Join-Path $meshDirectory 'MeshDecorationColorProbe.dxil' }
        if ($DxcPath) {
            $compiler = Resolve-LocalFile $DxcPath 'trusted DXC executable'
            if ([IO.Path]::GetFileName($compiler) -ine 'dxc.exe') { throw '-DxcPath must name dxc.exe.' }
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
    $PrecompilePipelines = $true
    $RequirePipelineWarmup = !$AllowIncompletePipelineDiscovery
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
    if ($PrecompilePipelines) {
        if (!$PipelineCacheRoot) {
            $PipelineCacheRoot = Join-Path $env:LOCALAPPDATA 'IraRationis/cache'
        }
        $PipelineCacheRoot = [IO.Path]::GetFullPath($PipelineCacheRoot)
        New-Item -ItemType Directory -Path $PipelineCacheRoot -Force | Out-Null
        Set-LaunchVariable 'IRX_SHADER_WORK_CACHE_ROOT' $PipelineCacheRoot
        Set-LaunchVariable 'IRX_HOST_SHADER_CACHE_DIR' (Join-Path $PipelineCacheRoot 'host-shaders-v1')
        Set-LaunchVariable 'IRX_HOST_SHADER_DISK_CACHE' '1'
        Set-LaunchVariable 'IRX_NATIVE_PSO_CACHE' '1'
        Set-LaunchVariable 'IRX_SHADER_COMPILER_WORKERS' ([string]$PipelineWorkers)
        Set-LaunchVariable 'IRX_SHADER_WORK_TRACE' '1'
        Set-LaunchVariable 'IRX_STARTUP_STATUS_WINDOW' '1'
        # Prewarm existing host shader variants (including state-dependent ones).
        Write-Host 'IRX phase 1/3: preparing built-in production host shader sources.'
        & $irx shader-warm (Join-Path $PipelineCacheRoot 'host-shaders-v1')
        $hostShaderCode = $LASTEXITCODE
        if ($hostShaderCode -eq 130) { throw 'Host shader warm-up cancelled.' }
        if ($hostShaderCode -ne 0) {
            if ($RequirePipelineWarmup) { throw "Host shader preparation failed: $hostShaderCode" }
            Write-Warning "Host shader preparation incomplete: $hostShaderCode"
        }
        if ($ShaderArchive) {
            $archive = (Resolve-Path -LiteralPath $ShaderArchive -ErrorAction Stop).Path
            $report = Join-Path $PipelineCacheRoot ('shader-precompile-' + [DateTime]::UtcNow.ToString('yyyyMMdd-HHmmss-fff') + '.tsv')
            Write-Host 'IRX phase 2/3: discovering and preparing guest shader corpus.'
            & $irx shader-precompile $archive $PipelineCacheRoot $report
            $shaderCode = $LASTEXITCODE
            if ($shaderCode -eq 130) { throw 'Shader precompilation cancelled.' }
            if ($shaderCode -ne 0) {
                if ($RequirePipelineWarmup) { throw "Shader preparation failed: $shaderCode" }
                Write-Warning "Shader preparation incomplete: $shaderCode. See $report."
            }
        }
        if ($RequirePipelineWarmup -and !$RequiredPipelineManifest) {
            throw 'Strict startup requires -RequiredPipelineManifest <authoritative required host PSO set>. Observed recipes alone do not prove complete title coverage.'
        }
        Write-Host 'IRX phase 3/3: creating native compute, graphics and mesh PSOs.'
        if ($RequiredPipelineManifest) { & $irx pipeline-warm $RequiredPipelineManifest }
        else { & $irx pipeline-warm }
        $warmCode = $LASTEXITCODE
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
    $native = Resolve-LocalFile (Join-Path (Split-Path -Parent $irx) 'irx-native.dll') 'native IRX support DLL'

    $run = Join-Path $root ('artifacts/validation/launch-' + (Get-Date -Format 'yyyyMMdd-HHmmss-fff') + "-$PID")
    New-Item -ItemType Directory -Path $run -ErrorAction Stop | Out-Null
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
    $manifest['endedUtc'] = [DateTime]::UtcNow.ToString('o')
    $manifest['exitCode'] = $code
    $manifest | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $manifestPath -Encoding utf8
    Write-Host ('IRX exit: {0} (0x{1:X8}) | {2}' -f $code, ([int]$code), $run)
    if ($code -ne 0) { throw "IRX exited with code $code. Review $run." }
}
finally {
    foreach ($name in $previous.Keys) {
        [Environment]::SetEnvironmentVariable($name, $previous[$name], 'Process')
    }
    Pop-Location
}
