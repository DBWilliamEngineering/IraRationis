// /*
//  * @file VertexFetchTranslation.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Drawing\VertexFetchTranslation.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using IraRationis.Graphics.Commands;
using IraRationis.Graphics.Drawing;
using IraRationis.Graphics.Drawing.Models;
using IraRationis.Graphics.Resources;
using IraRationis.Graphics.RootSignatures;
using IraRationis.Graphics.Shaders;
using IraRationis.Graphics.Shaders.Models;
using IraRationis.Shaders.Compute;
using IraRationis.Shaders.Containers;
using IraRationis.Shaders.Diagnostics;
using IraRationis.Shaders.Raster;
using IraRationis.Shaders.VertexFetch;
using IraRationis.Shaders.VertexFetch.Models;
using TerraFX.Interop.DirectX;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private static readonly HostShaderBytecodeCache TranslatedShaderCache = new(
        maximumEntries: 256,
        maximumBytes: 64L << 20);

    private static long _translatedShaderCacheHits;

    // This is an executable host-bytecode preparation stage, not draw execution.
    // A successful compiler or root-signature result does not establish PSO,
    // resource binding, memory coherence or guest output correctness.
    private static void PrepareVertexFetchTranslation(
        TextWriter report,
        RecordedCommandState state,
        GraphicsPipelineMetadata pipeline,
        string? directory,
        VertexFetchDrawRange? draw)
    {
        if (pipeline.Shaders.Count != 2
            || pipeline.Root != state.Graphics.Signature
            || !IsRootSignature(value: pipeline.Root))
        {
            report.WriteLine(
                value: "[graphics] R10 translation refused: expected a bound matching two-stage graphics pipeline.");

            return;
        }

        var vertex =
            pipeline.Shaders.SingleOrDefault(predicate: static shader => shader.Stage == 1);

        var pixel =
            pipeline.Shaders.SingleOrDefault(predicate: static shader => shader.Stage == 2);

        if (vertex == null || pixel == null)
        {
            report.WriteLine(value: "[graphics] R10 translation refused: missing vertex/pixel stage pair.");

            return;
        }

        try
        {
            var root = RootSignatureBlob(value: pipeline.Root)
                .ToArray();

            var pair =
                Rdna2VertexFetchCompiler.Translate(
                    vertex: vertex.Container.Bytes,
                    pixel: pixel.Container.Bytes,
                    root: root);

            report.WriteLine(
                value: $"[graphics] IRX-GFX-SHADER-R10: recognized native vertex-fetch / P0 half-RTZ shader pair; "
                + $"SRV t{pair.Register}, space{pair.Space}; position header=0x{pair.Position.HeaderOffset:X}, "
                + $"attribute header=0x{pair.Attribute.HeaderOffset:X}.");

            if (directory != null)
            {
                File.WriteAllText(
                    path: Path.Combine(
                        path1: directory,
                        path2: "translated-vs.hlsl"),
                    contents: pair.VertexSource);

                File.WriteAllText(
                    path: Path.Combine(
                        path1: directory,
                        path2: "translated-ps.hlsl"),
                    contents: pair.PixelSource);
            }

            // The Windows compiler is a system-provided native API invoked
            // directly by C# AOT. It does not add a C++ IRX project or bridge.
            var vertexShader = CompileHostShader(
                source: pair.VertexSource,
                profile: "vs_5_1",
                report: report);

            var pixelShader = CompileHostShader(
                source: pair.PixelSource,
                profile: "ps_5_1",
                report: report);

            if (directory != null)
            {
                if (vertexShader != null)
                {
                    File.WriteAllBytes(
                        path: Path.Combine(
                            path1: directory,
                            path2: "translated-vs.dxbc"),
                        bytes: vertexShader);
                }

                if (pixelShader != null)
                {
                    File.WriteAllBytes(
                        path: Path.Combine(
                            path1: directory,
                            path2: "translated-ps.dxbc"),
                        bytes: pixelShader);
                }
            }

            ValidateHostPipeline(
                pair: pair,
                vertexShader: vertexShader,
                pixelShader: pixelShader,
                pipeline: pipeline,
                depthBound: state.Depth.HasValue,
                report: report);

            if (draw is { } range)
            {
                InspectGuestSource(
                    pair: pair,
                    state: state,
                    draw: range,
                    report: report);
            }

            if (vertexShader != null && pixelShader != null)
            {
                report.WriteLine(
                    value: "[graphics] R10 host shader compilation passed for both stages (not bound or executed).");
            }

            report.WriteLine(
                value: $"[graphics] R10 draw remains blocked: PSO stream complete={pipeline.CompleteStream}; "
                + "persistent native PSO ownership, descriptor binding, resource coherence and execution remain outstanding.");
        }
        catch (Exception exception) when (exception is InvalidDataException
                                              or IOException
                                              or UnauthorizedAccessException
                                              or ArgumentException
                                              or NotSupportedException
                                              or OverflowException
                                              or DllNotFoundException
                                              or EntryPointNotFoundException
                                              or OutOfMemoryException)
        {
            report.WriteLine(
                value: $"[graphics] R10 translation refused: {exception.GetType().Name}: {exception.Message}");
        }
    }

    private static byte[]? CompileHostShader(
        string source,
        string profile,
        TextWriter report)
    {
        EnsureShaderWorkbench();

        var bytecode = TranslatedShaderCache.GetOrCompile(
            source: source,
            profile: profile,
            compile: Compile,
            reused: out var reused);

        if (!reused || bytecode == null)
        {
            return bytecode;
        }

        ShaderWork.NoteMemoryHit();
        var hits = Interlocked.Increment(location: ref _translatedShaderCacheHits);

        if (hits <= 4 || (hits & (hits - 1)) == 0)
        {
            report.WriteLine(
                value: $"[graphics] IRX-GFX-SHADER-R19: cache hit #{hits}, {profile}, bytes={bytecode.Length}.");
        }

        return bytecode;

        byte[]? Compile()
        {
            return CompileHostShaderCore(
                source: source,
                profile: profile,
                report: report);
        }
    }

    private static byte[]? CompileHostShaderCore(
        string source,
        string profile,
        TextWriter report)
    {
        return CompilePersistentShader(
            source: source,
            profile: profile,
            report: report);
    }

    private static byte[]? CompileShaderUncached(
        string source,
        string profile,
        TextWriter report)
    {
        // Cache hits never enter this method. Include offline warm compilation too.
        BeginShaderCompilation(profile: profile);
        var succeeded = false;
        var admitted = false;

        try
        {
            using (var waiting = ShaderWork.Begin(
                       operation: "compiler-admission",
                       identity: string.Empty,
                       profile: profile,
                       workload: source.Length))
            {
                ShaderCompilerSlots.Wait();
                admitted = true;
                waiting?.Complete();
            }

            var result = CompileShaderUncachedCore(
                source: source,
                profile: profile,
                report: report);

            succeeded = result != null;

            return result;
        }
        finally
        {
            if (admitted)
            {
                ShaderCompilerSlots.Release();
            }

            EndShaderCompilation(succeeded: succeeded);
        }
    }

    private static byte[]? CompileShaderUncachedCore(
        string source,
        string profile,
        TextWriter report)
    {
        var sourceBytes = Encoding.UTF8.GetBytes(s: source);
        var target = Encoding.ASCII.GetBytes(s: profile + "\0");
        var code = (nint)0;
        var errors = (nint)0;

        try
        {
            fixed (byte* text = sourceBytes)
            {
                fixed (byte* entry = "main\0"u8)
                {
                    fixed (byte* targetProfile = target)
                    {
                        // ENABLE_STRICTNESS | OPTIMIZATION_LEVEL3. No skip validation.
                        int resultCode;

                        var sourceIdentity = ShaderWork.IsEnabled
                            ? Convert.ToHexString(inArray: SHA256.HashData(source: sourceBytes))
                            : string.Empty;

                        using (var compiler =
                               ShaderWork.Begin(
                                   operation: "FXC-O3-D3DCompile",
                                   identity: sourceIdentity,
                                   profile: profile,
                                   workload: sourceBytes.Length))
                        {
                            resultCode = CompileHostShaderNative(
                                source: text,
                                size: (nuint)sourceBytes.Length,
                                name: null,
                                defines: null,
                                include: null,
                                entry: entry,
                                target: targetProfile,
                                flags1: 0x8800,
                                flags2: 0,
                                code: &code,
                                errors: &errors);

                            if (resultCode >= 0 && code != 0)
                            {
                                compiler?.Complete();
                            }
                        }

                        if (errors != 0)
                        {
                            var message = ReadShaderBlob(
                                blob: errors,
                                limit: 1024 * 1024);

                            report.WriteLine(
                                value:
                                $"[graphics] R10 {profile} compiler: {Encoding.UTF8.GetString(bytes: message).TrimEnd(trimChar: '\0')}");
                        }

                        report.WriteLine(value: $"[graphics] R10 {profile} compilation HRESULT=0x{resultCode:X8}.");

                        if (resultCode < 0 || code == 0)
                        {
                            return null;
                        }
                    }
                }
            }

            using var validation = ShaderWork.Begin(
                operation: "DXBC-structural-validation",
                identity: string.Empty,
                profile: profile);

            var bytes = ReadShaderBlob(
                blob: code,
                limit: 16 * 1024 * 1024);

            var container = ShaderContainer.Parse(memory: bytes);

            if (container.Part(fourCc: "SHEX") == null && container.Part(fourCc: "SHDR") == null)
            {
                throw new InvalidDataException(message: "Host compiler returned no executable shader bytecode.");
            }

            validation?.Complete();
            report.WriteLine(value: $"[graphics] R10 {profile} host DXBC bytes={bytes.Length}.");

            return bytes;
        }
        finally
        {
            if (errors != 0)
            {
                _ = HostRelease(value: errors);
            }

            if (code != 0)
            {
                _ = HostRelease(value: code);
            }
        }
    }

    private static byte[] ReadShaderBlob(
        nint blob,
        int limit)
    {
        // ID3DBlob: IUnknown (0..2), GetBufferPointer (3), GetBufferSize (4).
        var pointer = ((delegate* unmanaged[Stdcall]<nint, void*>)Slot(
            value: blob,
            index: 3))(blob);

        var size = ((delegate* unmanaged[Stdcall]<nint, nuint>)Slot(
            value: blob,
            index: 4))(blob);

        if (pointer == null || size == 0 || size > (nuint)limit)
        {
            throw new InvalidDataException(message: "Invalid host compiler blob size.");
        }

        return new ReadOnlySpan<byte>(
            pointer: pointer,
            length: checked((int)size)).ToArray();
    }

    private static bool TryPrepareVertexFetchHostState(
        GraphicsPipelineMetadata guest,
        bool depthBound,
        out GraphicsPipelineMetadata host,
        out uint colorFormat)
    {
        host = guest;
        colorFormat = 0;

        if (!guest.IsStream || !guest.CompleteStream || guest.InputLayout is { Length: > 0 })
        {
            return false;
        }

        var targets =
            guest.State.SingleOrDefault(predicate: static record => record.Kind == 15);

        var depthFormat =
            guest.State.SingleOrDefault(predicate: static record => record.Kind == 16);

        if (targets is not { Bytes.Length: 40 }
            || depthFormat is not { Bytes.Length: 8 }
            || BinaryPrimitives.ReadUInt32LittleEndian(source: targets.Bytes) != 15
            || BinaryPrimitives.ReadUInt32LittleEndian(source: targets.Bytes.AsSpan(start: 36)) != 1
            || BinaryPrimitives.ReadUInt32LittleEndian(source: depthFormat.Bytes) != 16)
        {
            return false;
        }

        colorFormat = BinaryPrimitives.ReadUInt32LittleEndian(source: targets.Bytes.AsSpan(start: 4));

        if (!VertexFetchColorPolicy.MatchesTarget(targets.Bytes, colorFormat)
            || !VertexFetchColorPolicy.Supports(colorFormat, depthBound))
        {
            return false;
        }

        if (depthBound)
        {
            return BinaryPrimitives.ReadUInt32LittleEndian(depthFormat.Bytes.AsSpan(4)) == 20;
        }

        return DepthTargetPolicy.TryGetHostState(
                guest: guest,
                depthBound: false,
                host: out host);
    }

    private static void ValidateHostPipeline(
        VertexFetchShaderPair pair,
        byte[]? vertexShader,
        byte[]? pixelShader,
        GraphicsPipelineMetadata pipeline,
        bool depthBound,
        TextWriter report)
    {
        if (_host == null)
        {
            report.WriteLine(value: "[graphics] R10 host root validation unavailable: no host device.");

            return;
        }

        if (!TryPrepareVertexFetchHostState(
                guest: pipeline,
                depthBound: depthBound,
                host: out var hostState,
                colorFormat: out var colorFormat))
        {
            report.WriteLine(value: "[graphics] Vertex-fetch validation refused the captured output-merger state.");

            return;
        }

        var root = SerializeHostRoot(
            pair: pair,
            report: report);

        if (root == null)
        {
            return;
        }

        var iid = RootSignatureId;
        var native = (void*)null;

        try
        {
            fixed (byte* blob = root)
            {
                var resultCode = CreateWorkbenchRootSignature(
                    nodes: 0,
                    data: blob,
                    size: (nuint)root.Length,
                    iid: &iid,
                    root: &native);

                report.WriteLine(
                    value: $"[graphics] R10 host CreateRootSignature HRESULT=0x{resultCode:X8}; "
                    + $"created={native != null} (validation only).");
            }

            if (native == null || vertexShader == null || pixelShader == null)
            {
                return;
            }

            var candidate = CreatePipelineCandidate(
                root: native,
                vertexShader: vertexShader,
                pixelShader: pixelShader,
                pipeline: hostState,
                report: report,
                allowDepthless: !depthBound,
                colorFormat: colorFormat,
                vertexFetch: true);

            if (candidate == 0)
            {
                return;
            }

            try
            {
                VerifyVertexFetchTranslatedDraw(
                    pair: pair,
                    root: (nint)native,
                    pipeline: candidate,
                    colorFormat: colorFormat,
                    depthBound: depthBound,
                    report: report);
            }
            finally
            {
                _ = HostRelease(value: candidate);
            }
        }
        finally
        {
            if (native != null)
            {
                _ = HostRelease(value: (nint)native);
            }
        }
    }

    private static byte[]? SerializeHostRoot(
        VertexFetchShaderPair pair,
        TextWriter report,
        bool rectangle = false,
        bool dualMask = false)
    {
        // Rebuild the validated version 1.1 root contract with host structures.
        // Do not rely on the console container checksum or copy guest pointers.
        var parameters = stackalloc D3D12_ROOT_PARAMETER1[2];

        parameters[0] = new D3D12_ROOT_PARAMETER1
        {
            ParameterType = (D3D12_ROOT_PARAMETER_TYPE)(rectangle
                ? 2
                : 3),
            ShaderVisibility = 0
        };

        parameters[0].Anonymous.Descriptor = new D3D12_ROOT_DESCRIPTOR1
        {
            ShaderRegister = pair.Register,
            RegisterSpace = pair.Space,
            Flags = 0
        };

        var maskRange = new D3D12_DESCRIPTOR_RANGE1
        {
            RangeType = D3D12_DESCRIPTOR_RANGE_TYPE.D3D12_DESCRIPTOR_RANGE_TYPE_SRV,
            NumDescriptors = 2
        };

        var maskSampler = new D3D12_STATIC_SAMPLER_DESC
        {
            Filter = D3D12_FILTER.D3D12_FILTER_MIN_MAG_MIP_POINT,
            AddressU = D3D12_TEXTURE_ADDRESS_MODE.D3D12_TEXTURE_ADDRESS_MODE_WRAP,
            AddressV = D3D12_TEXTURE_ADDRESS_MODE.D3D12_TEXTURE_ADDRESS_MODE_WRAP,
            AddressW = D3D12_TEXTURE_ADDRESS_MODE.D3D12_TEXTURE_ADDRESS_MODE_WRAP,
            MaxAnisotropy = 1,
            ComparisonFunc = D3D12_COMPARISON_FUNC.D3D12_COMPARISON_FUNC_NEVER,
            ShaderVisibility = D3D12_SHADER_VISIBILITY.D3D12_SHADER_VISIBILITY_PIXEL
        };

        if (dualMask)
        {
            parameters[1] = new D3D12_ROOT_PARAMETER1
            {
                ParameterType = D3D12_ROOT_PARAMETER_TYPE.D3D12_ROOT_PARAMETER_TYPE_DESCRIPTOR_TABLE,
                ShaderVisibility = D3D12_SHADER_VISIBILITY.D3D12_SHADER_VISIBILITY_PIXEL
            };

            parameters[1].Anonymous.DescriptorTable = new D3D12_ROOT_DESCRIPTOR_TABLE1
            {
                NumDescriptorRanges = 1,
                pDescriptorRanges = &maskRange
            };
        }

        var description = new D3D12_VERSIONED_ROOT_SIGNATURE_DESC
        {
            Version = (D3D_ROOT_SIGNATURE_VERSION)2
        };

        description.Anonymous.Desc_1_1 = new D3D12_ROOT_SIGNATURE_DESC1
        {
            NumParameters = dualMask
                ? 2U
                : 1U,
            pParameters = parameters,
            NumStaticSamplers = dualMask
                ? 1U
                : 0U,
            pStaticSamplers = dualMask
                ? &maskSampler
                : null,
            Flags = (D3D12_ROOT_SIGNATURE_FLAGS)(rectangle
                ? 1
                : 0)
        };

        var blob = (nint)0;
        var errors = (nint)0;

        try
        {
            var resultCode =
                SerializeWorkbenchRoot(
                    description: &description,
                    blob: &blob,
                    errors: &errors);

            report.WriteLine(value: $"[graphics] R10 host root serialization HRESULT=0x{resultCode:X8}.");

            if (errors != 0)
            {
                report.WriteLine(
                    value: Encoding
                        .UTF8.GetString(
                            bytes: ReadShaderBlob(
                                blob: errors,
                                limit: 1024 * 1024))
                        .TrimEnd(trimChar: '\0'));
            }

            return resultCode >= 0 && blob != 0
                ? ReadShaderBlob(
                    blob: blob,
                    limit: 1024 * 1024)
                : null;
        }
        finally
        {
            if (errors != 0)
            {
                _ = HostRelease(value: errors);
            }

            if (blob != 0)
            {
                _ = HostRelease(value: blob);
            }
        }
    }

    // A Windows pipeline stream candidate is constructed only when all required
    // guest state was captured. No guest pointer enters this host stream. This
    // returns an owned host PSO; the caller must release or transfer that reference.
    private static nint CreatePipelineCandidate(
        void* root,
        byte[] vertexShader,
        byte[] pixelShader,
        GraphicsPipelineMetadata pipeline,
        TextWriter report,
        byte[]? geometryShader = null,
        void* inputElements = null,
        uint inputCount = 0,
        bool allowDepthless = false,
        uint colorFormat = HostTextureViewFormats.Rgba8Unorm,
        bool depthOnly = false,
        bool vertexFetch = false)
    {
        var rectangle = geometryShader != null;
        var hasInput = inputElements != null && inputCount != 0;

        if (allowDepthless && !HasDisabledDepthStencil(pipeline: pipeline))
        {
            report.WriteLine(
                value: "[graphics] Depthless pipeline requires disabled depth, stencil, and depth bounds.");

            return 0;
        }

        if (inputElements == null != (inputCount == 0)
            || (rectangle && !hasInput)
            || (!hasInput && pipeline.InputLayout is { Length: > 0 })
            || (colorFormat == HostTextureViewFormats.A8Unorm && (rectangle || !allowDepthless)))
        {
            report.WriteLine(value: "[graphics] Host PSO input layout incompatible with selected shader path.");

            return 0;
        }

        if (!pipeline.IsStream
            || !pipeline.CompleteStream
            || pipeline.State.Count != 8
            || sizeof(D3D12_BLEND_DESC) != 328
            || sizeof(D3D12_RASTERIZER_DESC) != 44
            || sizeof(D3D12_DEPTH_STENCIL_DESC1) != 56
            || sizeof(D3D12_RT_FORMAT_ARRAY) != 36)
        {
            report.WriteLine(
                value: "[graphics] R10 native PSO validation refused: incomplete or unsupported stream layout.");

            return 0;
        }

        var seen = 0U;

        var fixedSize = 64
            + (rectangle
                ? 24
                : 0)
            + (hasInput
                ? 24
                : 0);

        var size = fixedSize;

        foreach (var record in pipeline.State)
        {
            var payload = ShaderPipelinePayloadSize(kind: record.Kind);

            var expected = payload == 0
                ? 0
                : (payload + 4 + 7) & ~7;

            if (expected == 0
                || record.Bytes.Length != expected
                || BinaryPrimitives.ReadUInt32LittleEndian(source: record.Bytes) != record.Kind
                || (seen & (1U << (int)record.Kind)) != 0
                || !IsPipelineStateCompatible(
                    record: record,
                    rectangle: rectangle,
                    allowDepthless: allowDepthless,
                    colorFormat: colorFormat,
                    depthOnly: depthOnly,
                    vertexFetch: vertexFetch))
            {
                report.WriteLine(
                    value: $"[graphics] R10 native PSO validation refused: unsupported state {record.Kind}.");

                return 0;
            }

            seen |= 1U << (int)record.Kind;

            size += expected;
        }

        // Exact eight state records, in any order. D3D12 validates the contents
        // of the standard-layout fixed-function structures at creation time.
        const uint required = (1U << 8)
            | (1U << 9)
            | (1U << 10)
            | (1U << 14)
            | (1U << 15)
            | (1U << 16)
            | (1U << 17)
            | (1U << 21);

        if (seen != required)
        {
            report.WriteLine(value: "[graphics] R10 native PSO validation refused: required state missing.");

            return 0;
        }

        var stream = new byte[size];
        var offset = fixedSize;

        foreach (var record in pipeline.State)
        {
            var payload = ShaderPipelinePayloadSize(kind: record.Kind);

            // Copy the tag and standard payload, not guest padding or pointers.
            record
                .Bytes.AsSpan(
                    start: 0,
                    length: 4 + payload)
                .CopyTo(destination: stream.AsSpan(start: offset));

            if (rectangle && record.Kind == 14)
            {
                BinaryPrimitives.WriteUInt32LittleEndian(
                    destination: stream.AsSpan(start: offset + 4),
                    value: 3);
            }

            offset += record.Bytes.Length;
        }

        var device2Id = new Guid(g: "30baa41e-b15b-475c-a0bb-1af5c5b64328");
        var device2 = (void*)null;
        var nativePipeline = (void*)null;

        try
        {
            var resultCode = (int)_host->QueryInterface(
                riid: &device2Id,
                ppvObject: &device2);

            if (resultCode < 0 || device2 == null)
            {
                report.WriteLine(value: $"[graphics] R10 ID3D12Device2 query HRESULT=0x{resultCode:X8}.");

                return 0;
            }

            fixed (byte* bytes = stream)
            {
                fixed (byte* vertex = vertexShader)
                {
                    fixed (byte* pixel = pixelShader)
                    {
                        fixed (byte* geometry = geometryShader)
                        {
                            if (((nuint)bytes & 7U) != 0)
                            {
                                report.WriteLine(
                                    value:
                                    "[graphics] R10 native PSO validation refused: stream is not pointer aligned.");

                                return 0;
                            }

                            Unsafe.WriteUnaligned(
                                destination: bytes + 8,
                                value: (nint)root);

                            Unsafe.WriteUnaligned(
                                destination: bytes + 16,
                                value: 1U); // VS

                            Unsafe.WriteUnaligned(
                                destination: bytes + 24,
                                value: (nint)vertex);

                            Unsafe.WriteUnaligned(
                                destination: bytes + 32,
                                value: (nuint)vertexShader.Length);

                            Unsafe.WriteUnaligned(
                                destination: bytes + 40,
                                value: 2U); // PS

                            Unsafe.WriteUnaligned(
                                destination: bytes + 48,
                                value: (nint)pixel);

                            Unsafe.WriteUnaligned(
                                destination: bytes + 56,
                                value: (nuint)pixelShader.Length);

                            if (rectangle)
                            {
                                Unsafe.WriteUnaligned(
                                    destination: bytes + 64,
                                    value: 5U); // GS

                                Unsafe.WriteUnaligned(
                                    destination: bytes + 72,
                                    value: (nint)geometry);

                                Unsafe.WriteUnaligned(
                                    destination: bytes + 80,
                                    value: (nuint)geometryShader!.Length);
                            }

                            if (hasInput)
                            {
                                var inputOffset = rectangle
                                    ? 88
                                    : 64;

                                Unsafe.WriteUnaligned(
                                    destination: bytes + inputOffset,
                                    value: 12U); // INPUT_LAYOUT

                                Unsafe.WriteUnaligned(
                                    destination: bytes + inputOffset + 8,
                                    value: (nint)inputElements);

                                Unsafe.WriteUnaligned(
                                    destination: bytes + inputOffset + 16,
                                    value: inputCount);
                            }

                            var description = new D3D12_PIPELINE_STATE_STREAM_DESC
                            {
                                SizeInBytes = (nuint)stream.Length,
                                pPipelineStateSubobjectStream = bytes
                            };

                            var iid = PipelineId;

                            resultCode =
                                CreateWorkbenchStreamPipeline(
                                    device: (ID3D12Device2*)device2,
                                    description: &description,
                                    iid: &iid,
                                    pipeline: &nativePipeline);

                            report.WriteLine(
                                value: $"[graphics] R10 native CreatePipelineState HRESULT=0x{resultCode:X8}; "
                                + $"created={nativePipeline != null}.");

                            if (resultCode < 0 || nativePipeline == null)
                            {
                                if (TraceHostRecording)
                                {
                                    ReportHostValidationMessages();
                                }

                                return 0;
                            }

                            var result = (nint)nativePipeline;

                            nativePipeline = null;

                            return result;
                        }
                    }
                }
            }
        }
        finally
        {
            if (nativePipeline != null)
            {
                _ = HostRelease(value: (nint)nativePipeline);
            }

            if (device2 != null)
            {
                _ = HostRelease(value: (nint)device2);
            }
        }
    }

    private static int ShaderPipelinePayloadSize(
        uint kind)
    {
        return kind switch
        {
            8 => sizeof(D3D12_BLEND_DESC),
            9 or 14 or 16 => sizeof(uint),
            10 => sizeof(D3D12_RASTERIZER_DESC),
            15 => sizeof(D3D12_RT_FORMAT_ARRAY),
            17 => 8,
            21 => sizeof(D3D12_DEPTH_STENCIL_DESC1),
            var _ => 0
        };
    }

    private static bool HasDisabledDepthStencil(
        GraphicsPipelineMetadata pipeline)
    {
        var depth = pipeline.State.SingleOrDefault(predicate: static record => record.Kind == 21);
        var format = pipeline.State.SingleOrDefault(predicate: static record => record.Kind == 16);

        return depth is { Bytes.Length: 64 }
            && format is { Bytes.Length: 8 }
            && BinaryPrimitives.ReadUInt32LittleEndian(source: format.Bytes.AsSpan(start: 4)) == 0
            && BinaryPrimitives.ReadUInt32LittleEndian(source: depth.Bytes.AsSpan(start: 4)) == 0
            && BinaryPrimitives.ReadUInt32LittleEndian(source: depth.Bytes.AsSpan(start: 16)) == 0
            && BinaryPrimitives.ReadUInt32LittleEndian(source: depth.Bytes.AsSpan(start: 56)) == 0;
    }

    private static bool IsPipelineStateCompatible(
        PipelineStateRecord record,
        bool rectangle,
        bool allowDepthless,
        uint colorFormat,
        bool depthOnly = false,
        bool vertexFetch = false)
    {
        var bytes = record.Bytes.AsSpan();

        // Validate the format selected for this shader candidate. D3D12 validates
        // the remaining standard fixed-function state when it creates the PSO.
        return record.Kind switch
        {
            14 => BinaryPrimitives.ReadUInt32LittleEndian(source: bytes[4..])
                == (rectangle
                    ? 19U
                    : 3U),
            15 when vertexFetch && !rectangle =>
                VertexFetchColorPolicy.Supports(colorFormat, !allowDepthless)
                && VertexFetchColorPolicy.MatchesTarget(bytes, colorFormat),
            15 when depthOnly => bytes.Length == 40
                && !bytes[4..40]
                    .ContainsAnyExcept(value: (byte)0),
            15 when colorFormat is HostTextureViewFormats.Rgba8Srgb
                    or LightingLookupRg
                    or LightingLookupRgUnorm
                    or LightingLookupRgb
                    or LightingLookupRgba
                && allowDepthless
                && !rectangle =>
                BinaryPrimitives.ReadUInt32LittleEndian(source: bytes[4..]) == colorFormat
                && !bytes[8..36]
                    .ContainsAnyExcept(value: (byte)0)
                && BinaryPrimitives.ReadUInt32LittleEndian(source: bytes[36..]) == 1,
            15 => colorFormat is HostTextureViewFormats.Rgba8Unorm or HostTextureViewFormats.A8Unorm
                && BinaryPrimitives.ReadUInt32LittleEndian(source: bytes[4..]) == colorFormat
                && (colorFormat != HostTextureViewFormats.A8Unorm
                    || !bytes[8..36]
                        .ContainsAnyExcept(value: (byte)0))
                && BinaryPrimitives.ReadUInt32LittleEndian(source: bytes[36..]) == 1,
            16 => BinaryPrimitives.ReadUInt32LittleEndian(source: bytes[4..]) == 20
                || ((rectangle || allowDepthless) && BinaryPrimitives.ReadUInt32LittleEndian(source: bytes[4..]) == 0),
            17 => BinaryPrimitives.ReadUInt32LittleEndian(source: bytes[4..]) == 1
                && BinaryPrimitives.ReadUInt32LittleEndian(source: bytes[8..]) == 0,
            var _ => true
        };
    }

    private static void VerifyVertexFetchExtent()
    {
        VerifyMaximumDepthCoverage();
        VerifyClearCoverage();
        PlanarColorVertexRange.Verify();
        RootDescriptorResolver.Verify();
        VerifyOrdinaryEntityMaskState();
        HostShaderBytecodeCache.Verify();
        VerifyVertexFetchDepthBounds();

        var pair = new VertexFetchShaderPair(
            VertexSource: string.Empty,
            PixelSource: string.Empty,
            Register: 3,
            Space: 0,
            Position: new VertexFetchField(
                HeaderOffset: 0,
                Components: 3),
            Attribute: new VertexFetchField(
                HeaderOffset: 12,
                Components: 4));

        Span<byte> header = stackalloc byte[16];

        header.Clear();

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: header,
            value: (64U << 7) | (12U << 3) | 3U);

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: header[12..],
            value: (128U << 7) | (16U << 3) | 4U);

        if (!Rdna2VertexFetchCompiler.TryGetReadExtent(
                pair: pair,
                header: header,
                firstVertex: 0,
                vertexCount: 3,
                maximumBytes: 1024,
                bytes: out var bytes)
            || bytes != 176
            || Rdna2VertexFetchCompiler.TryGetReadExtent(
                pair: pair,
                header: header,
                firstVertex: 0,
                vertexCount: 3,
                maximumBytes: 175,
                bytes: out var _)
            || Rdna2VertexFetchCompiler.TryGetReadExtent(
                pair: pair,
                header: header,
                firstVertex: uint.MaxValue,
                vertexCount: 2,
                maximumBytes: ulong.MaxValue,
                bytes: out var _)
            || Rdna2VertexFetchCompiler.TryGetReadExtent(
                pair: pair,
                header: header[..12],
                firstVertex: 0,
                vertexCount: 3,
                maximumBytes: 1024,
                bytes: out var _))
        {
            throw new InvalidOperationException(message: "R10 vertex fetch range validation failed.");
        }

        var synthetic = Rdna2VertexFetchCompiler.VerifySyntheticRecognition();

        Console.WriteLine(
            value: "[graphics-probe] R10 vertex fetch recognition and source-range planning passed (CPU only).");

        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var vertex = CompileHostShader(
            source: synthetic.VertexSource,
            profile: "vs_5_1",
            report: Console.Out);

        var pixel = CompileHostShader(
            source: synthetic.PixelSource,
            profile: "ps_5_1",
            report: Console.Out);

        var root = SerializeHostRoot(
            pair: synthetic,
            report: Console.Out);

        if (vertex == null || pixel == null || root == null)
        {
            throw new InvalidOperationException(message: "R10 synthetic host shader/root serialization failed.");
        }

        Console.WriteLine(
            value:
            "[graphics-probe] R10 synthetic host shader compilation and root serialization passed (no GPU draw).");

        var strip = SrgbTextureStripCompiler.VerifyAuthoredContracts();

        var stripVertex = CompileHostShader(
            source: strip.VertexSource,
            profile: "vs_5_1",
            report: Console.Out);

        var stripPixel = CompileHostShader(
            source: strip.PixelSource,
            profile: "ps_5_1",
            report: Console.Out);

        var stripRoot = SerializePlanarColorRoot(report: Console.Out);

        if (stripVertex == null || stripPixel == null || stripRoot == null)
        {
            throw new InvalidOperationException(message: "sRGB texture-strip host shader/root serialization failed.");
        }

        Console.WriteLine(
            value:
            "[graphics-probe] sRGB texture-strip host shader compilation and root serialization passed (no GPU draw).");

        if (CompileHostShader(
                source: DepthDownsampleCompiler.HostSource,
                profile: "ps_5_1",
                report: Console.Out)
            == null)
        {
            throw new InvalidOperationException(
                message: "Maximum-depth downsample host pixel shader compilation failed.");
        }

        Console.WriteLine(value: "[graphics-probe] Maximum-depth downsample host pixel shader compiled.");

        if (CompileHostShader(
                source: EntityMaskClearDepthCompiler.VertexSource,
                profile: "vs_5_1",
                report: Console.Out)
            == null
            || CompileHostShader(
                source: EntityMaskClearDepthCompiler.PixelSource,
                profile: "ps_5_1",
                report: Console.Out)
            == null)
        {
            throw new InvalidOperationException(
                message: "Entity-mask clear and depth-copy host shader compilation failed.");
        }

        Console.WriteLine(value: "[graphics-probe] Entity-mask clear and depth-copy host shaders compiled.");

        foreach (var format in new uint[] { 41, 56, 58, 16, 35, 37, 2, 28, 31 }
                     .Where(
                         predicate: static format =>
                             CompileHostShader(
                                 source: CurveLutCompiler
                                     .CreateHostSource(format: format),
                                 profile: "cs_5_1",
                                 report: Console.Out)
                             == null))
        {
            throw new InvalidOperationException(
                message: $"Curve LUT host shader compilation failed for format {format}.");
        }

        if (SerializeColorLutRoot() == null)
        {
            throw new InvalidOperationException(message: "Curve LUT shared compute root serialization failed.");
        }

        if (CompileHostShader(
                source: CurveLutCompiler.CreateHostSource(
                    format: 41,
                    segments: 3),
                profile: "cs_5_1",
                report: Console.Out)
            == null)
        {
            throw new InvalidOperationException(message: "Three-segment curve LUT host shader compilation failed.");
        }

        Console.WriteLine(
            value: "[graphics-probe] Curve LUT host shader variants and root serialization passed (no GPU dispatch).");

        VerifyIndexedUiSampler();
        VerifyIndexedUiDualAlpha();
        VerifyIndexedUiBatchedMask();
        VerifyIndexedUiBatchedDualTexture();
        VerifyIndexedUiTransformedTexture();

        //TODO: This is a crazy conditional we need to review...
        if (CompileHostShader(
                source: IndexedUiCompiler.VertexSource,
                profile: "vs_5_1",
                report: Console.Out)
            == null
            || CompileHostShader(
                source: IndexedUiCompiler.PixelSource,
                profile: "ps_5_1",
                report: Console.Out)
            == null
            || SerializeIndexedUiRoot() == null
            || CompileHostShader(
                source: IndexedUiCompiler.PlainPixelSource,
                profile: "ps_5_1",
                report: Console.Out)
            == null
            || SerializeIndexedUiRoot(twoTextures: false) == null
            || !IndexedUiCompiler.TryClassify(
                vertex: IndexedUiCompiler.VertexHash,
                pixel: IndexedUiCompiler.PixelHash,
                variant: out var dither)
            || dither != IndexedUiVariant.Dithered
            || !IndexedUiCompiler.TryClassify(
                vertex: IndexedUiCompiler.PlainVertexHash,
                pixel: IndexedUiCompiler.PlainPixelHash,
                variant: out var plainVariant)
            || plainVariant != IndexedUiVariant.Plain
            || CompileHostShader(
                source: IndexedUiCompiler.AlphaVertexSource,
                profile: "vs_5_1",
                report: Console.Out)
            == null
            || CompileHostShader(
                source: IndexedUiCompiler.AlphaPixelSource,
                profile: "ps_5_1",
                report: Console.Out)
            == null
            || !IndexedUiCompiler.TryClassify(
                vertex: IndexedUiCompiler.AlphaVertexHash,
                pixel: IndexedUiCompiler.AlphaPixelHash,
                variant: out var alphaVariant)
            || alphaVariant != IndexedUiVariant.AlphaMask
            || IndexedUiCompiler.TryClassify(
                vertex: IndexedUiCompiler.VertexHash,
                pixel: IndexedUiCompiler.PlainPixelHash,
                variant: out var _)
            || IndexedUiCompiler.TryClassify(
                vertex: IndexedUiCompiler.AlphaVertexHash,
                pixel: IndexedUiCompiler.PlainPixelHash,
                variant: out var _))
        {
            throw new InvalidOperationException(message: "Indexed UI host shader/root serialization failed.");
        }

        Console.WriteLine(
            value: "[graphics-probe] Indexed UI host shader compilation and root serialization passed (no GPU draw).");
    }

    private static void VerifyVertexFetchDepthBounds()
    {
        const float roundedMinimum = 5.0e-8f;
        var roundedMaximum = MathF.BitDecrement(x: 1.0f);

        if (!DepthTargetPolicy.IsEffectivelyDefaultBounds(
                minimum: 0.0f,
                maximum: 1.0f)
            || !DepthTargetPolicy.IsEffectivelyDefaultBounds(
                minimum: roundedMinimum,
                maximum: roundedMaximum))
        {
            throw new InvalidOperationException(
                message: "Vertex fetch rejected default or rounded default depth bounds.");
        }

        ReadOnlySpan<(float Minimum, float Maximum)> invalidBounds =
        [
            (1.0e-5f, 1.0f),
            (0.0f, MathF.BitDecrement(x: roundedMaximum)),
            (-roundedMinimum, 1.0f),
            (0.0f, MathF.BitIncrement(x: 1.0f)),
            (float.NaN, 1.0f),
            (0.0f, float.NaN),
            (0.0f, float.PositiveInfinity)
        ];

        foreach ((var minimum, var maximum) in invalidBounds)
        {
            if (DepthTargetPolicy.IsEffectivelyDefaultBounds(
                    minimum: minimum,
                    maximum: maximum))
            {
                throw new InvalidOperationException(message: "Vertex fetch accepted unsupported depth bounds.");
            }
        }
    }

    [LibraryImport(
         libraryName: "d3d12.dll",
         EntryPoint = "D3D12SerializeVersionedRootSignature"), UnmanagedCallConv(CallConvs = [typeof(CallConvStdcall)])]
    private static partial int SerializeRootNative(
        D3D12_VERSIONED_ROOT_SIGNATURE_DESC* description,
        nint* blob,
        nint* errors);

    [DefaultDllImportSearchPaths(paths: DllImportSearchPath.System32), LibraryImport(
         libraryName: "d3dcompiler_47.dll",
         EntryPoint = "D3DCompile"), UnmanagedCallConv(CallConvs = [typeof(CallConvStdcall)])]
    private static partial int CompileHostShaderNative(
        void* source,
        nuint size,
        byte* name,
        void* defines,
        void* include,
        byte* entry,
        byte* target,
        uint flags1,
        uint flags2,
        nint* code,
        nint* errors);
}
