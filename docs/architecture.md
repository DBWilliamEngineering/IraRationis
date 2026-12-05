# IRX architecture and research

Vindex / First Light. Source organization reviewed November 26, 2026. These are conceptual diagrams; implemented source is not equivalent to tested behavior. Research extensions describe IRX's development direction, not claims of worldwide novelty.

## Component ownership

Production code is grouped by responsibility and namespace. Data types live beneath the component that owns their contract, such as `HLE/Input/Models`, `Graphics/Descriptors/Models`, and `Media/Audio/Models`. Shared abstractions require a concrete cross-component responsibility; there is no catch-all model library. Authored types are top-level and have individual files. The partial `ConsoleGraphicsDevice` facade retains its public type identity while its source files are grouped by graphics responsibility.

Extraction makes dependencies visible but does not automatically remove them. Internal members shared with extracted behavior classes remain explicit review boundaries. Preserve native field layout and resource lifetime when simplifying those relationships. Prefer descriptive names, bounded ownership, and clear control flow; code metrics support design review but do not replace it.

The [architecture atlas](ARCHITECTURE-ATLAS.md) provides subsystem diagrams. [Runtime integration](RUNTIME-INTEGRATION.md) describes utility-context and authored-sample integration, while [diagnostics](DIAGNOSTICS.md) covers startup and performance evidence.

## Runtime boundary observation

`HleResolver` accepts an optional `IHostFunctionObserver` after normal host resolution. The C# runtime-bridge observer decorates selected resolved function pointers while retaining host provenance, allow-list policy, and dependency-loading decisions. Observation is opt-in and does not add an HLE module claiming the runtime DLL. This keeps diagnostic lifetime separate from guest service ownership.

Documented loader calls forward original arguments and results. Private initialization/query observers additionally require an inspected runtime fingerprint, module path, and export RVA. Observation alone leaves returned service interfaces untouched. Input callback/lookup records supply correlated timestamps without changing callback dispatch. Damon William William reported all tests passed for the latest changeset on November 26, 2026; detailed output was not supplied with that update, and agents did not independently execute them. Actual host integration and game progression remain pending. [Runtime service diagnostics](DIAGNOSTICS.md#runtime-service-bridge) describes coverage and [validation](RELEASING.md#runtime-bridge-diagnostic-validation) separates these results.

The separate `IRX_RUNTIME_LOCAL_SERVICES=1` option adds a C# HLE `GetProcAddress` route for the real loaded runtime's verified private query export. It dispatches local user, title-ID, and persistent-storage interfaces while retaining explicit host provider/interface routing. Unknown pairs return `E_NOINTERFACE`; the allowlist still requires review of complete method/handle contracts before broader compatibility claims. Local user handles belong to IRX, and user-add completion uses the real host async implementation and queue. A process-lifetime interface anchor and module reference preserve cached pointer validity. Storage returns a real per-title directory with bounded usage accounting. Tokens, privileges, and online authentication remain unsupported.

The [local runtime service handoff](runtime-services.md) records interface ownership, ordering, lifetimes, source locations, known limitations, and the build/capture sequence. These additions contain no C++ changes and have not yet established progress beyond Account Picker.

## Virtual unified memory (isolated research)

```mermaid
flowchart TD
    A[Guest virtual address] --> B[VirtualPageTable - 64 KiB software pages]
    B --> C[Host CPU virtual address]
    B --> D[Host GPU virtual address]
    B --> E[Residency strategy metadata]
    E -.-> F[Future adaptive residency and coherence]
    classDef research fill:#35171b,stroke:#b52837,color:#fff
    class B,E research
```

[VirtualPageTable](../IraRationis.Memory/VirtualMemory/VirtualPageTable.cs) supports map, translate and unmap. It does not modify hardware page tables or transparently intercept native accesses. It remains separate from title allocation and GPU submission.

```mermaid
flowchart LR
    A[Common CPU write workload] --> B[SystemUpload]
    A --> C[MirroredLocal]
    A --> D[GpuUpload]
    A --> E[ExistingSystemHeap]
    B --> F[GPU checksum]
    C --> F
    D --> F
    E --> F
    F --> G[Readback validation and timing]
```

Four backing strategies use a common checksum workload. Existing-system-memory heaps and GPU upload depend on hardware and driver support. No title performance advantage has been established.

Production physical mappings use [MappedViewIndex](../IraRationis.HLE/Memory/MappedViewIndex.cs) to find overlapping views and resolve aliases by contiguous portions. Its owner, [PhysicalPageModule](../IraRationis.HLE/Memory/PhysicalPageModule.cs), retains synchronization and section-handle ownership. Range lookup is O(log n + k) for n views and k overlaps; Windows mapping work and index updates add their own costs.

This index is not a CPU/GPU coherence manager. [VersionedUploadBuffer](../IraRationis.Graphics/Resources/VersionedUploadBuffer.cs) tracks explicit writes to an owned host buffer, not arbitrary guest-pointer writes or physical aliases. Broader VRAM residency requires those observations and fence-safe eviction. The current host materialization budget is 512 MiB with a 256 MiB resource limit.

## Managed graphics ABI

```mermaid
flowchart TD
    A[Console native call] --> B[Unmanaged C# callback]
    B --> C[Console-layout object / vtable]
    C --> D[Supported ABI handling]
    D --> E[Host COM function pointer]
    E --> F[TerraFX / D3D12]
    F --> G[Host GPU]
    C --> H[Unsupported-slot diagnostics]
    D -.-> I[Experimental shader and resource translation]
```

Source: [Graphics](../IraRationis.Graphics). Separate console and host layouts, explicit unmanaged calls and direct COM dispatch. Source includes host resource materialization, pipeline metadata, texture computer interfaces, query heaps and host DXR capability detection. The maintainer has reported recognizable guest UI rendering; that does not establish complete shader translation, guest ray tracing, coherent resources, or playable gameplay.

### Investigating a shader family

Run the corpus command against the `pipeline-inventory` directory of a captured launch. The report directory belongs under `artifacts`.

```powershell
& $publishedHost shader-corpus $pipelineInventory $reportDirectory 4
```

Start with `capture-events.tsv` to find the earliest operation-specific refusal, captured shader and root identity, and the descriptor views or attachments. Join the shader's container hash and program index to `programs.tsv`, `requirements.tsv`, and `bindings.tsv`. For an archive, use the source and record offset to recover the container. The native code hash groups programs that share instruction bytes. Keep the root layout, used resources, stage, wave size, and signature in the comparison because identical code can run in different pipeline contexts.

| Report | What to review |
| --- | --- |
| `requirements.tsv` | Reachable instructions per encoding family. An empty count means boundary decoding failed. Compare its counts and `opcodes.tsv` to pick work that will benefit many programs. |
| `signatures.tsv` | Stage semantics, register indices, masks, and component types. The parser reports opaque signatures when it lacks a verified format. |
| `native-roots.tsv`, `bindings.tsv` | The shader's user-data inputs and resource coordinates. Find the shared native root entries by `rootLayoutSha256`, then use the resource's slot, register, table offset, descriptor width, and type to trace the live binding. |
| `root-requirements.tsv`, `pipeline-combinations.tsv` | Root hashes by stage and the combinations of code, root, fixed state, and output records captured in the launch. |
| `decode-refusals.tsv`, `lowering-refusals.tsv`, `errors.tsv` | Boundary decoding failures, register probe limitations, and input problems. A partial corpus still writes its reports and returns a failure status for malformed input files. |

An encoding identifies how to read an instruction word. The opcode, operands, and stage context determine its effect. For example, `S_CMPK_LT_I32` sign-extends its 16-bit immediate before comparison and updates the scalar condition code that later branches read. Its unsigned counterpart zero-extends the same bits. IRX's [scalar probe](../IraRationis.Shaders/Scalar/ScalarFlowCompiler.cs) and [wave probe](../IraRationis.Shaders/Native/WaveRegisterCompiler.cs) emit bounded HLSL to check register effects. Compile these probes with DXC for Shader Model 6. [AMD RDNA 2 ISA reference](https://gpuopen.com/download/rdna2-shader-instruction-set-architecture.pdf)

| Family | State required for correct title execution |
| --- | --- |
| `SOP1`, `SOP2`, `SOPK`, `SOPC`, `SOPP` | Scalar registers, condition flags, valid branch targets, and any memory counters or hardware state that the instruction reads. |
| `VOP1`, `VOP2`, `VOPC`, `VOP3`, `VOP3P` | Per-lane register state, EXEC and VCC masks, wave width, numeric modes, and packed operands where applicable. |
| `SMEM`, `MUBUF`, `MTBUF`, `FLAT`, `GLOBAL`, `SCRATCH` | Live resource ranges, typed or untyped access, address spaces, and synchronization. Scratch storage belongs to each lane. |
| `MIMG`, `DS` | Image and sampler bindings, mip and view selection, and local or global data sharing. BVH intersection opcodes also need the guest acceleration-structure representation. |
| `VINTRP`, `EXP` | Interpolation inputs and stage outputs matched to the linked shader signatures and render target state. |

The December 2 capture recorded the three-output decoration pass and two mip reductions, then refused a block encoder dispatch. The archive metadata and live descriptors match the resource layout already used by the BC3 encoder. The new code's packed output and index math indicate BC7 Mode 6. A target-sensitive VOP3 opcode contributes to those indices. Desktop RDNA2 measurements show behavior that differs from the generic GFX10 interpretation, so validating the guest result requires a reference block readback with varied colors, alpha, and anchor indices. Compare the emitted block bytes and the pixels decoded from them before admitting the dispatch. [VIctory hardware observations](https://gf.openbay.app/Marvisak/VIctory/pulls/284)

### BC7 input views and block copies

The December 3 17:10 capture binds the known BC7 shader to a 256×256 mip through a linear RGBA8 SRV. IRX validates the view against the storage format and binds that exact mip and typed SRV. BC7's output transfer curve comes from the shader constants. The same compiled pipeline can sample either input format because D3D12 interprets the bytes through the bound view. The translation and PSO are cached per admitted program. [DXGI color conversion](https://learn.microsoft.com/en-us/windows/win32/direct3ddxgi/converting-data-color-space)

The next validation run showed that a persisted driver pipeline blob could load successfully and still return encoded RGB through an sRGB view. A controlled swap reproduced the wrong value with the same executable and bytecode. Image compute pipelines now build directly from bytecode and reuse the resulting PSO in the current process. Shader preparation still persists lowered source and compiled bytecode. [D3D12 cached pipeline state](https://learn.microsoft.com/en-us/windows/win32/api/d3d12/ns-d3d12-d3d12_cached_pipeline_state)

Point `IRX_BC7_PROBE_SHADER` at the local captured container and run `irx graphics-probe`. Midrange RGB and alpha checks cover both input formats and both shader output modes. When the matching `root-<sha256>.bin` is beside the shader, the probe also records the normal guest dispatch and copy on one list. It checks the completed writer and decodes the copied BC7 blocks from GPU readback. The fixture uses authored textures and owned allocations. A title capture is still required to evaluate mapped backing, scene pixels, and frame timing.

### Raw-buffer coalescing

The December 3 21:34 capture reached a workgroup of sixteen 64-lane waves that reads a bin table, scans adjacent records, and merges records across bin boundaries. Each merge updates the packed header and footer. The live constants supply the header size, payload shift, bin origin, bin width, and active bin count. The inventory contains two verified variants with different binding registers and equivalent instructions. [AMD RDNA 2 instruction reference](https://gpuopen.com/download/rdna2-shader-instruction-set-architecture.pdf)

IRX resolves the two raw UAV views and revalidates their resource generations and backing through ordered submission. The records remain CPU-authoritative for this path. The C# implementation stages the writes, checks that lanes in the same phase can execute independently, and publishes only the written record ranges and active bin prefix. The captured root and shader can be replayed against authored buffers by setting `IRX_RAW_COALESCING_PROBE_SHADER` and placing the matching `root-<sha256>.bin` beside the container.

### Heap compaction

The captured compaction dispatch finds free spans and live allocations, claims space through LDS atomics, writes allocation tags, then emits source and destination offsets to a structured UAV. Its status UAV contains the move count followed by two control dwords. The 22:12 trace binds a raw heap UAV, a raw status UAV, an eight-byte structured move UAV and a 48-byte CBV. Two programs in the inventory share the algorithm and table offsets while using different resource registers.

`HeapCompactionProgram` verifies the native instruction and binding metadata. The workgroup backend decodes scalar and vector operations once and advances two wave64 states through the same group barriers. It resolves scalar descriptor loads to staged ranges and serializes contested LDS atomics in ascending lane order. Running time scales with the instructions executed, active lane operations and number of dirty words. CPU-backed execution is admitted for these verified kernels after checking buffer extents, resource generations and physical aliasing. The submission path snapshots live data and publishes dirty ranges in guest queue order. [AMD RDNA 2 instruction reference](https://gpuopen.com/download/rdna2-shader-instruction-set-architecture.pdf)

Set `IRX_HEAP_COMPACTION_PROBE_SHADER` to a captured container with the matching `root-<sha256>.bin` beside it and run `irx graphics-probe`. The probe compares authored heap metadata, status and relocation records byte for byte. In a title run, `IRX-HEAP-COMPACTION RECORDED` confirms descriptor admission and `IRX-HEAP-COMPACTION COMPLETED` confirms publication. Assess the frames that follow to establish visible progress.

The relocation consumer takes one dispatch command from the 32-byte status UAV written by compaction. The title uses a 12-byte dispatch record, offset zero and no count buffer. IRX retains and bounds-checks the argument resource at recording, then reads the group count at the next ordered boundary. Each group releases the old allocation tags, copies the payload, updates the free-bin minima and writes the new allocation location. The captured VFX variant uses halfword indices in the location table. Direct dispatch and the single-record CPU-backed indirect form share the same bounds, alias and publication checks. [D3D12 indirect drawing](https://learn.microsoft.com/en-us/windows/win32/direct3d12/indirect-drawing)

Set `IRX_HEAP_RELOCATION_PROBE_SHADER` alongside the compaction fixture to exercise the pair. The authored test leaves a canary in the indirect argument buffer at recording, submits both operations in order, and compares payload bytes, old and new tags, free bins, location entries, argument words and the move list.

Mandy's shader study provides a reference for pairing native programs with their pipeline records and for handling stage inputs that require signature evidence. Verify IRX's corresponding stages with GPU execution and readback after host compilation, then measure frame times in the title. [Mandy shader library study](https://github.com/ProjectLeonida/mandy/blob/main/docs/shader_library.md)

### L.A.U.R.E.N. graphics translation

The December 4 09:21 capture completed the indirect VFX heap relocation, then reached two meshlet initialization shaders. The first writes one unsigned word. The other computes a global lane index and clears the prefix selected by the guest's inline count and dispatch dimensions. The same decoder recognizes constant raw stores used to initialize dispatch arguments. It requires the scalar descriptor load and wait, supported addressing and stores, and the expected control flow. [AMD RDNA 2 instruction reference](https://gpuopen.com/download/rdna2-shader-instruction-set-architecture.pdf)

The shader decoder, root layout, and live UAV each prove a different part of the operation. The native shader's binding identifies the guest table byte offset. The serialized D3D12 root signature independently proves a compute-visible table with a single UAV and, for the indexed form, one inline constant word. The runtime separately checks that the count word was written, snapshots its value, and checks the live view format, extent and CPU backing. The captured scalar root has an SRV range before the UAV in the desktop descriptor layout, so using the desktop descriptor index for the console table would resolve the wrong slot. [D3D12 resource binding specification](https://microsoft.github.io/DirectX-Specs/d3d/ResourceBinding.html)

Preparation is cached per compute pipeline for this store family. Recording retains the resource and queues its write, and submission rechecks the view and backing after earlier work. The indexed path makes one linear pass over the written bytes with a shared 64 KiB zero block. The store admits CPU-authoritative backing and validates the write extent against the UAV view. The pipeline inventory reports this structural eligibility as `native-typed-buffer-store` or `native-raw-buffer-store`. Title log entries marked `IRX-BUFFER-STORE COMPLETED` confirm actual publication.

Set `IRX_BUFFER_STORE_PROBE_DIR` to the December 4 09:21 `pipeline-inventory` directory and run `irx graphics-probe`. The replay covers both captured clears, two raw argument initializers, and the same scalar shader paired with a different valid root signature. It compares the whole authored buffer before and after submission and checks that later root-constant changes cannot affect the recorded dispatch.

### L.A.U.R.E.N. instruction profiling

Run `irx instruction-profile <title-log> <report-directory>` on a capture made with `IRX_VEH_PROFILE=1`. The report uses the largest checkpoint for each thread and opcode as a lower bound on emulations. `instruction-sites.tsv` gives the image-relative locations at sampled checkpoints. Use a CPU sampling trace from the same run to measure time at those locations.

The December 4 09:21 baseline records at least 65,536 emulations each of `MONITORX` and `MWAITX` on one thread. For ANEE, examine the guest loop around those two sites and identify how it rechecks its predicate, times out and handles wakeups. Compare the same startup or loading phase across runs before selecting a replacement. [AMD64 instruction reference](https://docs.amd.com/v/u/en-US/24594_3.37)

### Sampled texture backing authority

IRX reserves a virtual write range while a GPU resource is live. The physical mapping owner records the section and byte ranges covered at reservation and when a mapping appears during the resource's lifetime. Final resource release retires the live virtual reservation. The physical exclusions remain, including for aliases at other virtual addresses.

For a sampled view with no ready GPU producer, the CPU upload path can use a tracked replacement mapping if its bytes are outside the live reservations and historical physical exclusions. The mapping owner validates and reads the active ranges in one transaction. A recorded physical contract must match at submission.

An ordinary complete uncompressed CPU upload can use untracked committed private memory inside a retired virtual range. The allocation must be readable before and after the guarded read and have no live GPU reservation. The private rule applies to both direct staging and the full staged snapshot. Compressed sources, partial reads, and callers that require proof of backing identity still use the stricter path. [Windows virtual memory queries](https://learn.microsoft.com/en-us/windows/win32/api/memoryapi/nf-memoryapi-virtualquery)

The texture plan identifies active pages before taking the mapping lock. Detiling and GPU submission also run outside that lock. The `TextureSnapshot` timing stage measures the inclusive CPU duration of authority checks and reads. Treat GPU producer readiness, subresource coverage and synchronization as separate proofs. [D3D12 multi-engine synchronization](https://learn.microsoft.com/en-us/windows/win32/direct3d12/user-mode-heap-synchronization)

### Color atlas material admission

The December 3 capture completed BC7 encoding and the compressed mip copy before a color atlas draw rejected `0x18` in its final material record. To investigate a rejection like this, pair `constants.bin` and `materials.bin` from the atlas capture with the pixel program in the pipeline inventory. Trace each use of the material flag word in that program. For this shader, `0x18` has no effect. The translator keeps the original bits, validates the fields used by active effects, and reports an unsupported effect by name or bit mask.

Material validation also has to follow the native loop. A layer can consume a following mask record outside the selected draw range. The packer accounts for the extra descriptor slot and uploads the exact record. The renderer binds its texture only if mask opacity calls for sampling. Clip edges use the original interpolated coordinates, while layer and mask sampling use their respective projective coordinates. Layer admission runs in linear time over the retained records within a fixed descriptor budget.

Keep the atlas shader's typed constant buffer and separate vector load. Disassembling the original FXC output showed that it expanded a single dynamically addressed material read into comparisons against the whole buffer. The typed buffer retains direct indexing and preserves the same bytes and root binding. Check `dcl_constantbuffer` and the material loads in the generated DXBC when changing this layout. [HLSL shader model 5.1 resource binding](https://learn.microsoft.com/en-us/windows/win32/direct3d12/resource-binding-in-hlsl)

Use `irx graphics-probe` to exercise the atlas shader with authored materials and read back the selected mip and its untouched neighbor. A captured table can verify that admission and packing preserve the original material bytes. Pixel readback on authored inputs and title execution answer separate questions. In particular, dither remains deliberately gated until its cosine-based alpha test matches guest results.

### Separable texture filtering

The December 4 10:21 capture reaches a three-vertex texture filter after the decoration material pass. The pass reads a single source mip and writes a separate sRGB target mip. Both runs loaded the same filter pair. The 09:21 run reported later heap and meshlet work before it stopped, while the 10:21 log records this draw as its first failure.

The console table has a placed structured view of `(offset, weight)` pairs, the sampled texture view and a constant buffer. The pixel program loads the signed tap count, texture-coordinate step and explicit LOD. It samples two positions per tap with clamped bilinear filtering. The RGB variant accumulates weighted color and exports opaque alpha. The RGBA variant also weights color by sample alpha and divides by the accumulated alpha before packing its output. [AMD RDNA 2 instruction reference](https://gpuopen.com/download/rdna2-shader-instruction-set-architecture.pdf)

The scalar verifier proves the loads, bounded loop and sampler. Vector lowering tracks register definitions, interpolation and image waits before emitting equivalent HLSL. Both axes and color variants share the compiler. At submission, IRX gathers the bounded tap prefix, checks the source writer and non-aliasing backing, then uses the live sRGB SRV and RTV. It publishes only the written mip and preserves the diagnostic status of any input producer. Preparation is cached per pipeline. Execution uses constant scratch and performs two texture samples per tap per pixel. [D3D12 subresources](https://learn.microsoft.com/en-us/windows/win32/direct3d12/subresources)

With `IRX_SEPARABLE_FILTER_FIXTURES` pointing to the local archived stages and captured PSO, the graphics probe exercises both axes and both color variants. It verifies the guest draw, byte-range admission, late source production, mip-local ownership and a GPU readback of a nonuniform image. The CPU reference includes sRGB conversion, bilinear interpolation and alpha weighting. A tolerance of two 8-bit channel values covers rounding between the host render target and the reference.

### Procedural lighting lookup

The December 3 draw capture has a three-vertex fullscreen triangle, one `R11G11B10_FLOAT` render target, and a pixel shader with RGB exports. The generic vertex-fetch compiler's `Unsupported OSG1 shape` report follows the lighting path's failure to recognize the pixel program. The paired vertex shader exports two texture coordinates. The pixel program only reads components of `TEXCOORD0`, so the translation can eliminate the unused vertex buffer loads for that pair.

The native RGB program integrates Beckmann specular and Fresnel terms and a cosine-weighted diffuse term. The four-channel GGX and sheen program uses a different masking function and adds a sheen integral. The same root layout also contains a GGX program that normalizes by the sampled light weight and a four-lobe analytic scattering program. Each verified pixel identity selects its own equations and export width. Check both the shader output mask and live RTV format before reusing a host PSO. [AMD RDNA 2 instruction reference](https://gpuopen.com/download/rdna2-shader-instruction-set-architecture.pdf)

The draw uses the standard color attachment resolver. It requires a complete single-sample target, a full viewport and scissor, and fixed state that writes every stored color channel. Keep `SV_Position` in the host pixel signature to preserve the interpolator register consumed by `TEXCOORD0`. The queue publishes written content after completion. The packed RGB format uses the same typed view for sampling and exact-format transfers. Each integration pass costs O(width × height × samples), with at most 256 × 256 pixels and 1,024 samples per integral. The shared sample sequence avoids regenerating the same coordinates for each integral.

Use `irx graphics-probe` for numeric readback and queue ownership checks. The reference values come from scalar evaluation of the captured native instructions. Their final encoding includes the shader's half-precision round toward zero and, for packed RGB, the render target's smaller floating-point representation. The probe allows one storage step per channel for host arithmetic near quantization boundaries. The offline shader workbench can prepare bytecode from the verified container hashes. Follow the probe with a fresh title capture and look for `IRX-LIGHTING-LOOKUP GPU COMPLETED` with `authoritative=True`. [Direct3D floating-point conversion](https://microsoft.github.io/DirectX-Specs/d3d/archive/D3D11_3_FunctionalSpec.htm)

## Build-time ABI fallbacks

```mermaid
flowchart LR
    A[Roslyn incremental generator] --> B[Generated callbacks and lookup]
    B --> C[Compiled application]
    C --> D[Graphics dispatch table]
    D --> E[Explicit known method]
    D --> F[Diagnostic fallback]
```

[Generator](../IraRationis.Generators/MissingGraphicsSlotGenerator.cs). Build-time generation avoids shipping Roslyn as a runtime dependency. Known ABI registrations remain explicit.

## Build-aware compatibility diagnostics

```mermaid
flowchart TD
    A[Title build identification] --> B[Import and ABI preflight]
    B --> C[Compatibility inventory]
    C --> D[Execution]
    D --> E[Observed unsupported ABI]
    E --> F[Persisted blocker history]
    F -.-> B
```

This describes the diagnostic workflow reported in the existing README, not a complete static call graph. Compare logs against the exact code revision before attributing any runtime result.

## Validation boundary

Host adaptation begins with C# [capability snapshots](../IraRationis.Core/Hardware/HardwareCapabilityProbe.cs): runtime-usable SIMD, effective processors, physical-memory availability, and GC memory budget are distinct facts. GPU capability/budget capture uses the adapter already selected by host graphics initialization. These snapshots do not themselves create parallel preparation work or change residency limits.

Instruction-emulation policy also lives in C#. The native VEH boundary accepts an explicit options structure and can opt into a fresh page query for each single-line CLZERO destination, falling back to the existing region validator. It does not retain permission caches or broaden private-only loop batching. The [diagnostic contract](DIAGNOSTICS.md#fresh-resident-page-validation) separates query counters, execution checks, and performance evidence.

On November 26, 2026, the maintainer supplied a successful local build and passing runtime component, startup-evidence, versioned-upload, descriptor-binding CPU, and strict/legacy raw/Zlib storage-contract results. The [validation record](RELEASING.md#local-build-and-component-checks) identifies the reported success markers. These local results were not independently rerun during this documentation update and do not establish GPU, game, performance, or CI acceptance. Original startup video/audio, account completion, main menu, and gameplay need their own evidence.
