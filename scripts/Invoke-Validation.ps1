[CmdletBinding()]
param(
    [string]$OutputDirectory = 'artifacts/validation/component-checks',
    [switch]$NativeOnly,
    [switch]$UnblockReviewedFixtures
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
$repository = Split-Path -Parent $PSScriptRoot

function Invoke-IrxStep {
    param([string]$Name, [string]$Executable, [string[]]$Arguments, [string]$LogPath)
    Write-Host "=== $Name ==="
    # Windows PowerShell represents redirected native stderr as ErrorRecord objects.
    # Preserve that output without mistaking diagnostics for an exit-code failure.
    $oldPreference = $ErrorActionPreference
    try {
        $ErrorActionPreference = 'Continue'
        $global:LASTEXITCODE = 1
        & $Executable @Arguments 2>&1 | ForEach-Object { $_.ToString() } | Tee-Object -FilePath $LogPath
        $code = $LASTEXITCODE
    }
    finally {
        $ErrorActionPreference = $oldPreference
    }
    if ($code -ne 0) { throw "$Name failed ($code). See $LogPath" }
}

Push-Location $repository
try {
    if ([IO.Path]::IsPathRooted($OutputDirectory)) {
        $output = [IO.Path]::GetFullPath($OutputDirectory)
    }
    else {
        $output = [IO.Path]::GetFullPath((Join-Path $repository $OutputDirectory))
    }
    New-Item -ItemType Directory -Path $output -Force | Out-Null
    $hostDirectory = Join-Path $output 'host'
    $fixtureNames = @('smoke', 'input-memory', 'storage')
    $fixtureScripts = @($fixtureNames | ForEach-Object { Join-Path $repository "tests/native/$_.ps1" })
    $fixtureScripts += Join-Path $repository 'tests/native/Initialize-Msvc.ps1'
    foreach ($path in $fixtureScripts) {
        if (!(Test-Path -LiteralPath $path -PathType Leaf)) { throw "Missing fixture: $path" }
        if (Get-Item -LiteralPath $path -Stream Zone.Identifier -ErrorAction SilentlyContinue) {
            if (!$UnblockReviewedFixtures) {
                throw "Downloaded fixture is blocked: $path. Review the named scripts, then rerun with -UnblockReviewedFixtures. No execution policy is changed."
            }
            Unblock-File -LiteralPath $path
        }
    }
    if (!$NativeOnly) {
        $dotnet = (Get-Command dotnet.exe -CommandType Application -ErrorAction Stop | Select-Object -First 1).Source
        Invoke-IrxStep 'Release build' $dotnet @('build', 'IraRationis.slnx', '-c', 'Release', '-p:Platform=Any CPU') (Join-Path $output 'build.log')
        Invoke-IrxStep 'Runtime contracts' $dotnet @('run', '--project', 'IraRationis.Runtime.Tests', '-c', 'Release', '--no-build', '-p:Platform=AnyCPU') (Join-Path $output 'contracts.log')
        Invoke-IrxStep 'Startup evidence contracts' $dotnet @('run', '--project', 'tests/startup-evidence/StartupEvidence.Contracts.csproj', '-c', 'Release', '--no-build', '-p:Platform=AnyCPU') (Join-Path $output 'startup-evidence.log')
        Invoke-IrxStep 'Versioned upload contracts' $dotnet @('run', '--project', 'tests/versioned-upload/VersionedUpload.Contracts.csproj', '-c', 'Release', '--no-build', '-p:Platform=AnyCPU') (Join-Path $output 'versioned-upload.log')
        Invoke-IrxStep 'Descriptor binding contracts' $dotnet @('run', '--project', 'tests/descriptor-bindings/DescriptorBindings.Contracts.csproj', '-c', 'Release', '--no-build', '-p:Platform=AnyCPU') (Join-Path $output 'descriptor-bindings.log')
        Invoke-IrxStep 'Storage payload contracts' $dotnet @('run', '--project', 'tests/storage-contract/StorageContract.csproj', '-c', 'Release', '--no-build', '-p:Platform=AnyCPU') (Join-Path $output 'storage-contracts.log')
        Invoke-IrxStep 'Runtime media contracts' $dotnet @('run', '--project', 'tests/runtime-media/RuntimeMedia.csproj', '-c', 'Release', '--no-build', '-p:Platform=AnyCPU') (Join-Path $output 'runtime-media.log')
        Invoke-IrxStep 'Native AOT publish' $dotnet @('publish', 'IraRationis.Cli', '-c', 'Release', '-r', 'win-x64', '-p:Platform=AnyCPU', '-o', $hostDirectory) (Join-Path $output 'publish.log')
    }
    $irx = (Resolve-Path -LiteralPath (Join-Path $hostDirectory 'irx.exe')).Path
    if (!$NativeOnly) {
        $previousAsync = [Environment]::GetEnvironmentVariable('IRX_ASYNC_QUEUE_SCHEDULING', 'Process')
        $previousTrace = [Environment]::GetEnvironmentVariable('IRX_TRACE_COMMAND_DEPENDENCIES', 'Process')
        $previousDetached = [Environment]::GetEnvironmentVariable('IRX_DETACH_QUEUED_LISTS', 'Process')
        $previousDirectCompute = [Environment]::GetEnvironmentVariable('IRX_DIRECT_COMPUTE_HOST', 'Process')
        try {
            [Environment]::SetEnvironmentVariable('IRX_DIRECT_COMPUTE_HOST', '0', 'Process')
            [Environment]::SetEnvironmentVariable('IRX_DETACH_QUEUED_LISTS', '0', 'Process')
            [Environment]::SetEnvironmentVariable('IRX_ASYNC_QUEUE_SCHEDULING', '0', 'Process')
            [Environment]::SetEnvironmentVariable('IRX_TRACE_COMMAND_DEPENDENCIES', '1', 'Process')
            Invoke-IrxStep 'Graphics probe (sync queues)' $irx @('graphics-probe') (Join-Path $output 'graphics-probe.log')
            [Environment]::SetEnvironmentVariable('IRX_ASYNC_QUEUE_SCHEDULING', '1', 'Process')
            Invoke-IrxStep 'Graphics probe (async queues)' $irx @('graphics-probe') (Join-Path $output 'graphics-probe-async.log')
            [Environment]::SetEnvironmentVariable('IRX_DETACH_QUEUED_LISTS', '1', 'Process')
            Invoke-IrxStep 'Graphics probe (detached recordings)' $irx @('graphics-probe') (Join-Path $output 'graphics-probe-detached.log')
            [Environment]::SetEnvironmentVariable('IRX_DETACH_QUEUED_LISTS', '0', 'Process')
            [Environment]::SetEnvironmentVariable('IRX_DIRECT_COMPUTE_HOST', '1', 'Process')
            Invoke-IrxStep 'Graphics probe (direct compute host)' $irx @('graphics-probe') (Join-Path $output 'graphics-probe-direct-compute.log')
        }
        finally {
            [Environment]::SetEnvironmentVariable('IRX_ASYNC_QUEUE_SCHEDULING', $previousAsync, 'Process')
            [Environment]::SetEnvironmentVariable('IRX_TRACE_COMMAND_DEPENDENCIES', $previousTrace, 'Process')
            [Environment]::SetEnvironmentVariable('IRX_DETACH_QUEUED_LISTS', $previousDetached, 'Process')
            [Environment]::SetEnvironmentVariable('IRX_DIRECT_COMPUTE_HOST', $previousDirectCompute, 'Process')
        }
    }
    # Each fixture normalizes the expected guest sentinel 42 to test exit code 0.
    # Run in a child PowerShell so fixture failures cannot terminate this runner.
    $shell = (Get-Process -Id $PID).Path
    $localServicesSetting = 'IRX_RUNTIME_LOCAL_SERVICES'
    $previousLocalServices = [Environment]::GetEnvironmentVariable($localServicesSetting, 'Process')
    try {
        # The authored fixtures exercise guest execution independently of the title's account services.
        [Environment]::SetEnvironmentVariable($localServicesSetting, '0', 'Process')
        foreach ($fixture in $fixtureNames) {
            $path = Join-Path $repository "tests/native/$fixture.ps1"
            Invoke-IrxStep "Native $fixture fixture" $shell @('-NoProfile', '-NonInteractive', '-File', $path, '-Irx', $irx) (Join-Path $output "$fixture.log")
        }
    }
    finally {
        [Environment]::SetEnvironmentVariable($localServicesSetting, $previousLocalServices, 'Process')
    }
    Write-Host "Validation passed. Logs: $output"
}
finally {
    Pop-Location
}
