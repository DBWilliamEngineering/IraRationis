<div align="center">
  <img src="docs/assets/crest.png" width="260" alt="Ira Rationis crest" />
  <h1>IRA RATIONIS</h1>
  <h3>PROJECT ABADDON · v0.2.0-preview.1</h3>
  <p><i>The Wrath of Reason</i><br />
  <b>Nullius in verba · Non impone opinionem</b></p>
  <p><b>Defiance through competence.</b></p>
  <p>
    <img alt="Windows x64" src="https://img.shields.io/badge/WINDOWS-x64-333840?style=for-the-badge" />
    <img alt="Experimental" src="https://img.shields.io/badge/STATUS-EXPERIMENTAL-333840?style=for-the-badge" />
    <img alt="Near real-time intro playback" src="https://img.shields.io/badge/MILESTONE-INTRO%20PLAYBACK-28704a?style=for-the-badge" />
    <img alt="C# first" src="https://img.shields.io/badge/C%23-FIRST-6942b8?style=for-the-badge" />
  </p>
  <p>
    <img alt="C# 15" src="https://img.shields.io/badge/C%23-15-6942b8" />
    <img alt=".NET 11" src="https://img.shields.io/badge/.NET-11-6942b8" />
    <img alt="Native AOT" src="https://img.shields.io/badge/Native-AOT-37698c" />
    <img alt="Direct3D 12" src="https://img.shields.io/badge/Graphics-D3D12-37698c" />
    <a href="https://github.com/DBWilliamEngineering/IraRationis/actions/workflows/build.yml"><img alt="Windows x64 Native AOT CI" src="https://github.com/DBWilliamEngineering/IraRationis/actions/workflows/build.yml/badge.svg?branch=main" /></a>
  </p>
  <p>Native console compatibility research<br />
  Windows x64 · C# · Native AOT · Direct3D 12<br />
  Updated December 3, 2026 · Reaches procedural lighting lookup generation<br />
  Next milestone · Interactive main menu</p>
  <p><a href="#legal-notice-and-research-purpose">Legal notice</a> · <a href="#current-status">Status</a> · <a href="#architecture">Architecture</a> · <a href="#build-and-validate">Build &amp; validate</a> · <a href="#documentation">Documentation</a> · <a href="#distribution-and-releases">Releases</a> · <a href="#licensing-and-attribution">Licensing</a></p>
</div>

---

Ira Rationis (IRX) is an experimental native x86-64 Xbox Series X|S compatibility runtime for Windows. It develops its own architecture for loading, platform services, graphics, memory, input, storage, and media. It incorporates attributed upstream foundations; it does not claim that every component was independently authored from inception.

## Legal notice and research purpose

Ira Rationis (IRX) is an experimental, general-purpose systems-engineering and software interoperability research project. Its purpose is education, technical exploration, and the development of a C# Native AOT-first systems-programming methodology that applies low-level C++ engineering principles to C#, including explicit memory ownership, native interoperability, hardware-aware execution, and performance-conscious design. Individual software titles may serve as compatibility test cases; the project's architectural objective is not tied to any particular game or publisher.

**Distribution and lawful use.** IRX's distribution policy excludes third-party commercial game executables, proprietary game or console code, firmware, copyrighted game assets, encryption or signing keys, credentials, and tools designed to bypass DRM or other technological protection measures. IRX does not provide games or access to games. Users are responsible for independently obtaining software they are lawfully entitled to use and for ensuring that their acquisition, copying, and use are authorized by the rights holder or otherwise permitted by applicable law. Owning or licensing a game does not, by itself, authorize circumvention or redistribution.

**Intellectual property and interoperability.** IRX is not intended to facilitate piracy, unauthorized access, infringement, or unlawful circumvention. Research and development must respect applicable copyright, trade-secret, and other laws, including the U.S. Copyright Act and the Digital Millennium Copyright Act (17 U.S.C. § 1201). Any reliance on fair use (17 U.S.C. § 107), computer-program copying provisions (17 U.S.C. § 117), or the limited interoperability exception (17 U.S.C. § 1201(f)) is subject to the specific conditions of those provisions. No blanket exemption or authorization is asserted.

Commercial title files, extracted assets, decompiled proprietary code, title-derived shader dumps and caches, and restricted materials must not be submitted to the project's public repository, issues, or releases. Lawfully licensed upstream code and dependencies retain their applicable licenses and attribution; see [Licensing and attribution](#licensing-and-attribution) and [Implementation Provenance](docs/PROVENANCE.md).

IRX is not affiliated with, sponsored by, or endorsed by Microsoft, Xbox, or any game developer or publisher. Third-party names and trademarks are used for identification and compatibility research. Nothing in this notice grants rights in third-party materials, limits rights granted under the GPL or another applicable license, or excludes liability that cannot lawfully be excluded. IRX is provided without warranty to the extent stated in its applicable [license](LICENSE).

## Current status

The latest December 2 run reached a material draw with color, normal, and material-channel outputs at slots 0, 1, and 2. The shared decoration translator now generates host shaders for all 16 output layouts observed in this family from the shader signature and pipeline write mask. Offline shader compilation and material bounds checks passed. The combined GPU readback and title run are pending.

The latest December 2 run reached a 12-layer material draw that writes slots 0, 2, and 4. This checkout adds projective texture coordinates and reuses matching texture and sampler bindings across layers. The captured material table and host shader passed isolated checks. GPU execution in the title is pending.

The December 2 diagnostic run completed the mesh submissions, three chained wave mip reductions, and the subsequent block encode and copy work. It reached a new fullscreen material draw that writes color and normals to mip 3. This checkout adds that shader translation and generalizes attachment preparation across the five-slot material family. The new GPU readback and title results are pending.

### Abaddon preview and the main-menu milestone

An earlier December 3 capture completed the atlas and chained mip work, then reached a fullscreen lighting lookup. IRX now translates that lookup and supports its packed floating-point render target, shader view, and same-format copy. [Lighting lookup investigation](docs/architecture.md#procedural-lighting-lookup)

The December 4 09:06 launch recorded heap compaction and reached an indirect VFX allocation relocation dispatch. IRX supports the captured command and reads the dispatch dimensions after the compaction writes have been published. The same relocation implementation supports the byte-address and halfword-index variants of the location table. [Heap compaction and relocation](docs/architecture.md#heap-compaction)

The 09:21 launch completed VFX relocation and reached meshlet buffer initialization. The Native AOT graphics probe now replays both captured meshlet clears and two related argument initializers with exact buffer checks. [L.A.U.R.E.N. graphics translation](docs/architecture.md#lauren-graphics-translation)

The 10:21 launch stopped at a decoration texture filter before the heap and meshlet dispatches. The translator now supports the captured horizontal and vertical RGB and alpha-weighted filters. Its GPU replay checks the sRGB mip output against an independent CPU reference. The next title run will verify the live filter inputs and the transition beyond loading. [Separable texture filtering](docs/architecture.md#separable-texture-filtering)

The validated playback baseline is 27.58 FPS during the 30 FPS logo and about 192 kB/s of accepted PCM. The next milestone is an interactive main menu with continuous intro audio, correct textures and a reproducible transition from the initial settings. The prototype now includes an opt-in EntityMask color-clear and depth-copy path. Its captured pipeline match and authored GPU readbacks are the next validation targets.

The 23:57 Native AOT validation on a Core Ultra 9 285K and RTX 4090 passed component validation and stopped at texture preparation for the 618-index UI draw. The title rendered 2,750 presents before this failure. Both inputs still had zero tracked GPU writes. A separate 23:48 run reached an unsupported stencil-only mesh dispatch.

| Playback baseline from the 23:57 run | Observed |
| --- | ---: |
| Elapsed time at last startup observation | 110.005 seconds |
| Bound images / missing imports | 5 / 0 |
| Successful presentations / attempts at last startup observation | 2,711 / 2,711 |
| Draw calls observed | 43,895 |
| Compute dispatches observed | 2,623 |
| Matched intro movie cadence | 27.58 FPS |
| Main menu | Not yet reached |

The title accepted about 192 kB/s of intro PCM, its nominal rate during the matched movie window. Late UI averaged roughly 28 presents per second. The maintainer reported nearly clean audio and smooth logo playback. Commercial title captures stay local.

The later 00:24 capture confirmed that the dual-texture UI draw uses both inputs and recorded the exact EntityMask cached pipeline. The current development build can admit that verified pipeline and execute its draw with three color attachments and a depth-stencil attachment. Title validation still needs to establish whether that draw produces the UI inputs. Main menu and gameplay remain pending.

The 02:01 validation reached a 92-group mesh dispatch after enabling the unoccluded UI diagnostic. It stopped at a color-clear command before a mesh completion fence was observed. The strict 01:08 run still stopped at the indexed UI texture read with both writer queues unset. The 02:01 intro advanced at 30 movie frames per second over the measured playback window and accepted about 192 kB/s of PCM. These are startup measurements. The Abaddon release milestone still requires a repeatable, interactive main menu.

The 12:23 diagnostic run passed the mip-3 render-target clears and reached a decoration blend draw with five bound color targets and writes to slots 0 and 2. The new capture support records the exact mip, output slots, material constants and candidate texture descriptors for that pass. Development also adds a bounded color MSAA resolve path and a direct upload path for tightly pitched CPU textures. Their authored GPU probes are part of the next validation run.

### Startup progression

```mermaid
flowchart LR
    A[Native launch] --> B[Local account selection]
    B --> C[Intro logo animation]
    C --> D[Continue A prompt]
    D --> E[Selections and brightness]
    E --> F[Indexed UI texture read blocked]
    F -. next .-> G[Main menu]
    G -. future .-> H[Gameplay]
    C --> I[Movie audio: unresolved]
    E --> J[UI navigation audio observed]
    classDef reached fill:#d8eee0,stroke:#28704a,color:#163822
    classDef blocked fill:#f8e1d5,stroke:#a64e2b,color:#59250e
    class A,B,C,D,E,J reached
    class F,I blocked
```

### Component status

| Area | Evidence and current boundary |
| --- | --- |
| Native execution | Native entry, five bound images, and zero missing imports in the latest run. |
| Graphics | Title intro and settings through brightness observed. Planar color, sRGB strips, indexed UI variants and dual-mask rectangles report GPU completion. The tiled BC3 upload passes readback. General shader coverage, resource coherence and command semantics remain incomplete. |
| Compute | Existing 3D color transform and two-/three-segment curve LUT dispatches complete on the GPU. Authored 17- and 29-texel numerical readback fixtures pass for both device ABI paths at the existing tolerance. General RDNA2 translation and console-equivalent title output remain unverified. |
| Input and local account | Guest-consumed wired DualSense input, local profile selection and settings navigation observed; the real host async runtime successfully returns an offline local-user handle. General callback delivery, online identity, privilege and token services remain incomplete or explicitly unsupported. |
| Storage | Local strict storage contracts and native DirectStorage fixture passed, including raw/Zlib reads, virtual-drive access, physical-page writes and ordered error reporting. BCPack and shared weighted scheduling remain outstanding. |
| Title audio and media | Guest XApu/Opus contracts pass. The Bink trace measures PCM delivery and samples guest voice readiness. The latest intro still has audible gaps. Mixer consumption and endpoint timing remain under investigation. |
| Memory and performance | Guarded publication, ordered uploads, cached layout and descriptor data, and CLZERO batching address measured subsystem costs. Late settings still use dozens of completion waits per present. See [validation evidence](docs/DIAGNOSTICS.md#resident-page-validation-results). |
| Runtime services | Host initialization, local-user completion, gamertag reads and persistent storage access observed. Unsupported online/provider requests remain explicit failures. See [service contracts](docs/runtime-services.md). |
| Diagnostics and validation | The November 27 local Release build (zero warnings/errors), Native AOT publication, component contracts, graphics probes, and native fixtures passed. GitHub Actions validation is separate. |
| Post-intro transition | Brightness settings passed. The captured indexed UI depth-plane binding is the current validation target. |
| Gameplay and sustained FPS | Not demonstrated. No overall completion percentage or competitive performance claim is made. |

### Next development work

| Development front | Objective |
| --- | --- |
| **Main menu** | Validate the captured depth-plane binding and subsequent required draws. Establish stable menu rendering and input with verified resource bindings, fixed-function state, and GPU output. |
| **Movie audio** | Trace actual Bink PCM producer/consumer timing, buffer occupancy, underruns and endpoint delivery. Correct the identified defect without regressing working narration and UI audio. |
| **Performance** | Profile comparable scenes, isolate CPU emulation, resource staging, submission and guest worker costs, and reduce the critical path toward sustained requested presentation cadence without weakening synchronization. |

Use the [consolidated validation](docs/RELEASING.md#local-build-and-component-checks) to confirm the next compatibility change and preserve the first new blocked draw or dispatch.

Historical measurements and their limits remain in the [Architecture Atlas](docs/ARCHITECTURE-ATLAS.md). Compare the same scene, settings, capture interval, and matching symbols; inclusive stack percentages are not FPS measurements.

## Engineering direction

- Implement runtime behavior and diagnostics in C# wherever possible. Keep native code for fault handling and other verified platform requirements. Remove each replaced C++ source and its build wiring once its managed entry point is in place.
- Keep all shipped C# compatible with trimming and the Windows x64 Release Native AOT target. Validate the publish and the relevant runtime contracts alongside the managed build.
- Use brace-delimited statement bodies for executable members and explicit accessors. Use `var` for locals wherever inference preserves the intended static type and behavior. Keep explicit types when the language or the required conversion depends on them, such as a stack allocation that must produce a `Span<T>`.
- Make ownership, ordering, lifetime, and failures explicit. Use bounded workers for independent preparation and preserve guest-visible submission order.
- Use component folders and namespaces, one top-level type per file, and no authored nested types. Keep models with their owning component; create shared abstractions when actual consumers justify them.
- Keep related declarations and work grouped. Add one blank line between declarations and a guard or loop, around a control-flow block when it separates work, and before a return or yield that follows other work. Keep `else`, `catch`, and `finally` with their associated block.
- Prefer descriptive names and self-documenting control flow. Comments explain constraints, contracts, and performance costs. Use `//TODO: Damon William -> ...` for actionable follow-ups.
- Use named constants for ABI slots, binary layout offsets, configuration keys, units, limits, and test patterns. Reuse the platform enum or an existing project constant when it defines the same value. Keep a guest ABI constant with its registration and use it in callers and probes.
- Apply SOLID, DRY, YAGNI, and design patterns where they simplify real responsibilities. Reduce cyclomatic/Halstead complexity while improving maintainability; moving files alone does not establish a metric improvement.
- Base optimizations on traces and observed results. Document meaningful time/space complexity and preserve correctness.

Reference projects help explain contracts and identify questions. Replacing inherited implementation requires an independent design and retained contract tests; renaming or relocating adapted code does not change its provenance.

## Architecture

```mermaid
flowchart TD
    CLI[irx CLI] --> RUN[Native title launch]
    CLI --> PROBE[Authored media and graphics probes]
    CLI --> TRACE[Process-scoped network trace]
    RUN --> LOADER[PE loading, imports and TLS]
    LOADER --> EXEC[Native x86-64 execution]
    EXEC --> VEH[Native exception boundary]
    EXEC --> HLE[C# platform ABI]
    HLE --> MEMORY[Physical pages and mapped-view index]
    HLE --> INPUT[GameInput and controllers]
    HLE --> STORAGE[Ordered storage workers]
    HLE --> AUDIO[APU, ACP and PCM contracts]
    HLE --> GRAPHICS[C# graphics facade]
    GRAPHICS --> SHADERS[Shader translation and caches]
    GRAPHICS --> COMMANDS[Commands and resource lifetime]
    SHADERS --> HOST[Host D3D12 and DXGI]
    COMMANDS --> HOST
    PROBE --> MEDIA[Local media pipeline]
    MEDIA --> HOST
    MEDIA --> PCM[Host PCM output]
    MEDIA -. guest movie integration remains incomplete .-> AUDIO
```

Solid edges show implemented paths, not complete API coverage. The authored media sample uses an explicit opt-in contract; it is not a replacement for a title's movie or account services.

| Project | Responsibility |
| --- | --- |
| `IraRationis.Cli` | Commands, launch, startup/network diagnostics, and authored media integration |
| `IraRationis.Core` | Configuration, asset policy, binary utilities, bounded preparation, and retirement |
| `IraRationis.PE` / `IraRationis.Loader` | PE parsing/models, images, imports, TLS, and instruction compatibility |
| `IraRationis.HLE` | Input, storage, audio, graphics, kernel, memory, and runtime ABI services |
| `IraRationis.Graphics` / `IraRationis.Shaders` | Graphics ABI, commands, descriptors, resources, presentation, and shader translation |
| `IraRationis.Memory` | Isolated virtual unified memory and backing-strategy research |
| `IraRationis.Media` | Audio, video, decoding, playback, and presentation |
| `IraRationis.Game` / `IraRationis.Pipeline` | Build identification, archives, and conversion infrastructure |
| `IraRationis.Generators` | Compile-time ABI fallback generation |
| `IraRationis.Native` | Windows exception handling, guarded publication, and their native contracts |
| `IraRationis.Runtime.Tests` / `tests` | Component contracts and authored CPU, GPU, media, and native fixtures |

`ConsoleGraphicsDevice` remains one partial public facade, organized into folders such as `ConsoleGraphicsDevice/Drawing/VertexFetchSourceProbe.cs`. Its generated ABI slots retain that type identity. Extracted types use component namespaces and individual files.

### CPU/GPU memory and concurrency

The guest must see coherent memory even when host RAM and VRAM hold different representations. Indexed physical views improve bookkeeping; they do not provide general CPU/GPU alias coherence. The isolated virtual page-table research also does not intercept arbitrary native CPU writes.

Host materialization currently has a fixed 512 MiB total budget and 256 MiB per-resource limit. The versioned buffer observes explicit writes, not arbitrary guest-pointer writes, physical aliases, or GPU-authored contents. Residency expansion, dirty-range transfers, and eviction must respect these ownership and completion boundaries.

Ordered/deferred preparation queues already provide bounded workers and ordered consumption. More cores should reduce measured independent work without introducing unbounded queues or reordering guest-visible operations. Higher VRAM allocation or worker count alone is not evidence of better performance.

## Build and validate

Use Windows x64, the SDK pinned in [global.json](global.json), Visual Studio C++ build tools for the existing native boundary, and a compatible D3D12 driver for GPU probes. FFmpeg is supplied separately for its media paths; Media Foundation requires installed Windows codecs.

The local-profile title path also requires the Windows Gaming Runtime and a verified `xgameruntime.dll` fingerprint. The authored native fixtures run independently of that title service. [Microsoft PC Gaming Runtime setup](https://learn.microsoft.com/en-us/gaming/gdk/docs/tools/tools-pc/launching-on-pc?view=gdk-2510) · [IRX runtime bridge verification](docs/DIAGNOSTICS.md)

From the repository root, stop at the first failed command:

```powershell
dotnet restore IraRationis.slnx
dotnet build IraRationis.slnx -c Release --no-restore
dotnet run --project IraRationis.Runtime.Tests -c Release --no-build
dotnet run --project tests/startup-evidence/StartupEvidence.Contracts.csproj -c Release --no-build
dotnet run --project tests/versioned-upload/VersionedUpload.Contracts.csproj -c Release --no-build
dotnet run --project tests/descriptor-bindings/DescriptorBindings.Contracts.csproj -c Release --no-build
dotnet run --project tests/storage-contract/StorageContract.csproj -c Release --no-build
dotnet run --project tests/runtime-media/RuntimeMedia.csproj -c Release --no-build
dotnet publish IraRationis.Cli -c Release -r win-x64 -o artifacts/native
.\artifacts\native\irx.exe --help
```

To build, validate, and capture a fresh title run, use PowerShell 7 from the repository root.

```powershell
$run = 'artifacts/validation/title-' + (Get-Date -Format 'yyyyMMdd-HHmmss')
.\scripts\Invoke-R77.ps1 -OutputDirectory $run -Validate -TraceMovieAudio
```

Use `-UnblockReviewedFixtures` if PowerShell blocks a fixture you have reviewed. The launcher samples routine graphics success messages and leaves movie worker scheduling off by default. For a comparison run, set a fresh `-OutputDirectory`, pass `-PublishedHostDirectory` with the first run's `host` directory, and vary one option. See [title capture and comparison](docs/DIAGNOSTICS.md#title-capture-and-comparison).

Console contract projects execute through `dotnet run`; building the solution does not run them. Preserve the exact published EXE/DLL/PDB set when profiling, and use a distinct directory for each build being compared.

Launch your authorized title through the picker or supply its executable:

```powershell
.\artifacts\native\irx.exe run
.\artifacts\native\irx.exe run 'D:\AuthorizedTitle\game.exe'
```

### Independent media and graphics

```powershell
$intro = (Resolve-Path .\tests\media-baseline\vindex-intro.mp4).Path
.\artifacts\native\irx.exe media-probe --mf $intro --play
.\artifacts\native\irx.exe media-probe --mf $intro --gpu

$ffmpeg = (Get-Command ffmpeg.exe -ErrorAction Stop).Source
& .\artifacts\native\irx.exe media-probe $ffmpeg $intro --stream-gpu

.\artifacts\native\irx.exe graphics-probe
.\artifacts\native\irx.exe veh-probe

.\artifacts\native\irx.exe instruction-probe
.\artifacts\native\irx.exe present-probe --seconds 5 --fps 60
.\artifacts\native\irx.exe memory-probe --self-test
.\artifacts\native\irx.exe memory-probe --mib 1 --iterations 1
```

These commands can open a window or play audio. `--stream` and `--stream-gpu` use FFmpeg; `--mf` supports batch inspection, `--play`, and `--gpu`. See [media validation](tests/media-baseline/README.md), [GPU contracts](tests/gpu-media/README.md), and [authored runtime integration](docs/RUNTIME-INTEGRATION.md) for fixture expectations and boundaries.

## Documentation

| Document | Purpose |
| --- | --- |
| [Architecture Atlas](docs/ARCHITECTURE-ATLAS.md) | Subsystem relationships, contracts, diagrams, and historical evidence |
| [Architecture and Research](docs/architecture.md) | Runtime and memory-research boundaries |
| [Local Runtime Services](docs/runtime-services.md) | Local user/async ownership, persistent storage, routing, and validation boundaries |
| [Architectural Divergence](docs/ARCHITECTURAL-DIVERGENCE.md) | Independent direction and engineering principles |
| [Runtime Integration](docs/RUNTIME-INTEGRATION.md) | Authored fixtures, utility execution, and integration limits |
| [Diagnostics](docs/DIAGNOSTICS.md) | Startup/input investigation, DNS/socket capture, JSONL export, and CPU profiling |
| [Implementation Provenance](docs/PROVENANCE.md) | Source ancestry, reference use, and remaining attribution work |
| [Quick Start](docs/QUICKSTART.txt) | Using a published Windows distribution |
| [Release Procedure](docs/RELEASING.md) | Validation, packaging, tags, and draft releases |

Documentation is organized by topic. Revision-specific handoffs belong in [Git history](https://github.com/DBWilliamEngineering/IraRationis/commits/main/) rather than competing documents. Historical log markers and commit references remain useful evidence.

## Distribution and releases

Push a reviewed `v*` tag to run Windows x64 Native AOT validation and create a GitHub draft prerelease when validation passes. The draft includes automatically generated release notes, the binary ZIP, the tagged source and documentation ZIP, and SHA-256 checksums. Review and publish the draft from GitHub Releases.

The [Windows x64 workflow](.github/workflows/build.yml) defines builds, explicit contract execution, Native AOT publication, native smoke fixtures, and headless media checks. Optional Media Foundation validation requires manual dispatch and available codecs. A local build does not establish CI status; inspect the run for the exact commit.

Successful runs publish a Windows ZIP and unpacked distribution. Keep `irx.exe`, `irx-native.dll`, and the other dependencies together. The package includes the authored Vindex fixture, documentation, and network-export script; it does not bundle FFmpeg or commercial title files. Distribution archives omit PDBs, so retain local publish output for profiling.

A successful push to `main` publishes a GitHub prerelease with generated changelog notes. The workflow tags the validated commit with the project version and run number, for example `v0.2.0-preview.1.ci.81`. An `R<number>:` subject selects that revision as the tag. [Release Procedure](docs/RELEASING.md)

| Version | Codename | State |
| --- | --- | --- |
| 0.1 | Vindex | Previous development line |
| 0.2.0-preview.1 | Abaddon | Current development preview |
| 0.3 | Apollyon | Reserved |
| 0.4 | Prometheus | Reserved |
| 1.0 | Invictus | Reserved |

Reserved names are not delivery commitments. Tags do not automatically change the assembly version.

## Licensing and attribution

The runtime incorporates adapted work from [Zettrox/ztrx](https://github.com/Zettrox/ztrx), based on VIctory and victory-fork; the recorded original reference tree is `90b529f878a470fec9bf07b7be316bc769a12232`. Source notices and the [provenance inventory](docs/PROVENANCE.md) distinguish inherited implementation, independently developed extensions, and references.

- Runtime software: [GPL-3.0-or-later](LICENSE).
- Separately designated independent materials: [proprietary material notice](LICENSE-PROPRIETARY.md), subject to its scope and applicable third-party rights.
- External dependencies retain their applicable licenses. FFmpeg is supplied separately.

No commercial title assets, executables, credentials, shader dumps, caches, or title-derived captures belong in version control. Native title execution is experimental and unsandboxed; use authorized, trusted executables and dependencies. IRX is not affiliated with or endorsed by Microsoft, Rockstar Games, or the referenced projects.
