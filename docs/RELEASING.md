# Build, validation, and release engineering

The Windows Native AOT workflow uses the SDK in `global.json` and the x64 MSVC tools for the existing native bridge and synthetic fixtures. The maintainer supplied a successful local build and passing component-contract results on November 26, 2026, as recorded below. These local results do not establish a new CI result, GPU acceptance, integrated game compatibility, or performance improvement.

## Local build and component checks

The November 26, 2026 maintainer-supplied output reports:

| Check | Reported result |
| --- | --- |
| Local build | Successful |
| Runtime components | `Runtime component tests passed.` |
| Startup evidence | `IRX-R50 CPU contracts passed.` |
| Versioned uploads | `IRX-R51 CPU contracts passed.` |
| Descriptor bindings | `IRX-R52 CPU contracts passed.` |
| Storage payloads | All strict/legacy raw and Zlib checks passed: exact output, short-output policy, overflow rejection, and invalid Zlib rejection |

This is maintainer-supplied local evidence, not an independent rerun or a CI result. It does not report a pass for every command below; Native AOT publication, native/media/GPU probes, game startup, and physical output require their own results. Historical `IRX-Rxx` success markers identify existing contract suites and do not restore release-based implementation naming.

Run from the repository root. The solution uses `Any CPU`; individual projects use `AnyCPU`. Explicitly selecting each prevents an inherited MSVC `Platform=x64` environment from selecting a nonexistent solution configuration or a different project output directory. Publication still targets `win-x64`.

```powershell
dotnet restore IraRationis.slnx -p:Configuration=Release -p:Platform="Any CPU"
dotnet build IraRationis.slnx -c Release --no-restore -p:Platform="Any CPU"
dotnet run --project IraRationis.Runtime.Tests -c Release --no-build -p:Platform=AnyCPU
dotnet run --project tests/startup-evidence/StartupEvidence.Contracts.csproj -c Release --no-build -p:Platform=AnyCPU
dotnet run --project tests/versioned-upload/VersionedUpload.Contracts.csproj -c Release --no-build -p:Platform=AnyCPU
dotnet run --project tests/descriptor-bindings/DescriptorBindings.Contracts.csproj -c Release --no-build -p:Platform=AnyCPU
dotnet run --project tests/storage-contract/StorageContract.csproj -c Release --no-build -p:Platform=AnyCPU
dotnet run --project tests/runtime-media/RuntimeMedia.csproj -c Release --no-build -p:Platform=AnyCPU
dotnet publish IraRationis.Cli -c Release -r win-x64 -p:Platform=AnyCPU -o artifacts/native
```

Check each exit status and stop on failure. Use a separate publish directory when retaining a build's exact EXE/DLL/PDB identity for profiling.

```powershell
$irx = (Resolve-Path artifacts/native/irx.exe).Path
& $irx memory-probe --self-test
& $irx veh-probe
& $irx instruction-probe
python tests/smoke.py $irx
& ./tests/native/smoke.ps1 $irx
& ./tests/native/input-memory.ps1 $irx
& ./tests/native/storage.ps1 $irx
dotnet msbuild tests/native/runtime-audio/RuntimeAudio.proj -t:Build
```

The native probe scripts convert their expected synthetic success sentinel into exit code zero. For native audio launch and optional speaker acceptance, follow its [acceptance instructions](../tests/native/runtime-audio/README.md).

`instruction-probe` compares baseline and resident-page destination validation on owned synthetic allocations. It checks exact cache-line writes, changing protections, guard preservation, commitment changes, page boundaries, mapped aliases, and copy-on-write isolation. It returns nonzero on a contract failure. Damon William William supplied passing `veh-probe` and `instruction-probe` output on November 26, 2026; see the [resident-page validation results](DIAGNOSTICS.md#resident-page-validation-results). The newly added instruction-option/ABI and capability-report tests in the runtime component suite have not separately been reported as executed; earlier component results do not cover those additions. Build and publish the managed executable and native DLL together because the handler now passes an explicit options ABI.

## Runtime bridge diagnostic validation

Damon William William supplied the earlier `Runtime bridge diagnostic contracts passed.` output before the local-service work, then reported all tests passed for the latest changeset on November 26, 2026. Detailed per-command output was not supplied with the later report. Agents have statically reviewed the new query sampling, host-async adapter, local-user, routing, and persistent-storage contracts but have not independently built or executed them. This is maintainer-reported validation, not CI or actual title integration. The next step is a fresh local-service game capture. Host-interface allowlist review remains open; see the [service handoff](runtime-services.md).

The bridge/service tests use authored unmanaged-callable C# targets, owned memory, temporary files, and a controlled async fixture. They do not load or initialize the real gaming runtime, authenticate an online user, or make network requests. The fixture checks protocol ordering and ownership; actual Windows runtime queue dispatch needs a title run. Both the regular component suite and `--runtime-bridge-only` include the new service contracts. A separate Native AOT publication exercises them in the execution model used by the game host.

`PublishAot` is configured locally in the test executable's project, as it is in the CLI project. Do not pass `-p:PublishAot=true` globally: MSBuild forwards that setting to referenced projects, including the compiler's `netstandard2.0` source generator, which produces `NETSDK1207`. The generator's framework is intentional; ordinary test builds and `dotnet run` remain managed.

Run from the repository root, stopping on the first failure:

```powershell
dotnet build IraRationis.slnx -c Release -p:Platform="Any CPU"
if ($LASTEXITCODE -ne 0) { throw 'Solution build failed.' }

dotnet run --project IraRationis.Runtime.Tests -c Release --no-build -p:Platform=AnyCPU
if ($LASTEXITCODE -ne 0) { throw 'Component tests failed.' }

dotnet publish IraRationis.Runtime.Tests -c Release -r win-x64 `
    -p:Platform=AnyCPU -o artifacts/local-services-contracts
if ($LASTEXITCODE -ne 0) { throw 'Native AOT contract publication failed.' }

& .\artifacts\local-services-contracts\IraRationis.Runtime.Tests.exe --runtime-bridge-only
if ($LASTEXITCODE -ne 0) { throw 'Native AOT bridge contracts failed.' }

dotnet publish IraRationis.Cli -c Release -r win-x64 `
    -p:Platform=AnyCPU -o artifacts/local-services
if ($LASTEXITCODE -ne 0) { throw 'Game-host publication failed.' }
```

The final authored-contract marker remains `Runtime bridge diagnostic contracts passed.` Existing coverage includes full-width arguments, opaque options, exact HRESULT/output handling, both error channels, aliases/ordinals, conflicting addresses, throwing writers, and cached callbacks after disposal. Owned-page fixtures check guard preservation, page-edge terminators, cross-page GUID/pointer reads, permission changes, and reserved pages. New checks cover per-interface sampling and failure visibility, async lifetime/order, local handles and UTF-8 names, interface routing, persistent paths and bounded disk accounting. A passing prior binary does not cover these additions. Compilation and execution remain maintainer validation and do not establish the actual Account Picker outcome.

Then follow the [local runtime service capture](DIAGNOSTICS.md#local-runtime-service-capture) in PowerShell 7. Keep its EXE/DLL/PDB files together in the new publication directory; retain the prior `runtime-bridge` and `native-validation` builds for comparison. These runtime-service changes add no C++ implementation.

## Media and GPU acceptance

Select a trusted FFmpeg executable for independent synthetic decoding:

```powershell
$ffmpeg = (Get-Command ffmpeg.exe -ErrorAction Stop).Source
$fixture = (Resolve-Path tests/media-baseline/fixture.mp4).Path
$intro = (Resolve-Path tests/media-baseline/vindex-intro.mp4).Path

dotnet run --project tests/media-baseline/MediaBaseline.csproj -c Release --no-build -p:Platform=AnyCPU -- $ffmpeg $fixture
& $irx media-probe $ffmpeg $intro --stream
& $irx media-probe $ffmpeg $intro --stream-gpu
& $irx media-probe --mf $intro --play
& $irx media-probe --mf $intro --gpu
```

`--stream` and `--stream-gpu` require FFmpeg. `--mf` uses installed Media Foundation codecs and supports batch playback with `--play` or `--gpu`. Review visible output, sound, presented/skipped counts, and termination. The original Vindex fixture has 60 video frames over approximately two seconds; decoder padding can affect audio duration. Independent playback does not establish guest movie or account-service integration.

On Windows with D3D12 hardware, also run:

```powershell
& $irx graphics-probe
dotnet run --project tests/gpu-media/GpuMedia.csproj -c Release --no-build -p:Platform=AnyCPU
dotnet run --project tests/gpu-media/GpuMedia.csproj -c Release --no-build -p:Platform=AnyCPU -- --clip $intro
```

See [runtime integration](RUNTIME-INTEGRATION.md) for the authored native sample ABI and utility contexts, and [diagnostics](DIAGNOSTICS.md) for game-run observation and network capture.

## Continuous integration

The [workflow](../.github/workflows/build.yml) builds the solution, runs component and contract tests, publishes Native AOT, checks native entry/input/storage/audio fixtures, and performs noninteractive FFmpeg decoding. Its optional `test_native_media` workflow-dispatch input enables a headless Media Foundation check on a runner with suitable codecs.

GPU presentation, physical controller behavior, audible output, and guest startup remain local acceptance work. Compiling a GPU test does not execute it. Inspect the first failing step and its complete log; do not suppress failures to produce an artifact.

## Distribution and symbols

Successful validation uploads `irx-win-x64.zip` and the unpacked distribution. Extract the entire package and keep `irx-native.dll` beside `irx.exe`. The self-contained package includes the original Vindex clip, quick-start instructions, documentation, and license files. FFmpeg and commercial game assets are not bundled.

Distribution excludes PDB files. Local publication retains the matching NativeAOT and native-bridge symbols. Preserve them with the exact binaries used for a trace; a later build's PDB is not interchangeable.

## Automatic releases and manual drafts

The current workflow has two separate mechanisms:

- Each successful push to `main` creates an annotated tag on the validated commit and publishes a prerelease with the Windows binary ZIP, matching tracked-source ZIP, SHA-256 manifest, and GitHub's generated release notes. Ordinary commits use the version from `Directory.Build.props` and the workflow run number, such as `v0.2.0-preview.1.ci.81`. A commit subject beginning with `R<number>:` selects that revision tag.
- A directly pushed `v*` tag triggers validation and creates a draft prerelease with the same assets. The release job uses the repository workflow token to create its automatic tags. GitHub suppresses the resulting tag push as a trigger for another build.

The normal validation job is read-only. Tags do not change the assembly version automatically.

Before a version-tag release:

1. Review the intended commit and its validation results. Confirm tracked files exclude game data, credentials, private traces, caches, and generated build output.
2. Retain applicable licenses and attribution, and review dependency notices and corresponding-source requirements.
3. Select a new `v*` tag, such as `v0.1.0`, for the validated source. Inspect the Actions result for that exact tagged commit.
4. Download the archives, verify checksums and contents, and review the draft notes before publishing manually.

Reruns reuse the release tag. If asset upload left a draft, the workflow refreshes the package and publishes it for a `main` push or keeps it as a draft for a directly pushed tag. It verifies the required assets on an already published release. Successful packaging is separate evidence from working game startup, graphics correctness, or performance.
