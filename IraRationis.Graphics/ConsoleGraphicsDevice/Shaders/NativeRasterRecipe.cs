using System.Buffers.Binary;
using System.Runtime.InteropServices;
using TerraFX.Interop.DirectX;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

// Versioned x64 host ABI, not a guest stream. Pointer-bearing subobjects are
// serialized explicitly; unknown types are refused. Local trusted cache only.
internal static unsafe class NativeRasterRecipe
{
    internal const int MaximumBytes = 32 * 1024 * 1024;

    private const int MaximumStreamBytes = 4096;

    private const int MaximumInputElements = 32;

    private const int MaximumSemanticBytes = 127;

    internal const int Legacy = 1;

    internal const int Stream = 2;

    internal const int Diagnostic = 3;

    private static bool Shader(
        uint kind)
    {
        return kind is 1 or 2 or 3 or 4 or 5 or 24 or 25;
    }

    private static int FixedSize(
        uint kind)
    {
        return kind switch
        {
            8 => sizeof(D3D12_BLEND_DESC),
            9 or 13 or 14 or 16 or 18 or 20 => sizeof(uint),
            10 => sizeof(D3D12_RASTERIZER_DESC),
            11 => sizeof(D3D12_DEPTH_STENCIL_DESC),
            15 => sizeof(D3D12_RT_FORMAT_ARRAY),
            17 => sizeof(DXGI_SAMPLE_DESC),
            21 => sizeof(D3D12_DEPTH_STENCIL_DESC1),
            var _ => 0
        };
    }

    private static Part Fixed<T>(
        uint kind,
        T value) where T : unmanaged
    {
        return FixedPart(
            kind: kind,
            data: new ReadOnlySpan<byte>(
                pointer: &value,
                length: sizeof(T)));
    }

    private static Part FixedPart(
        uint kind,
        ReadOnlySpan<byte> data)
    {
        var bytes = data.ToArray();

        // Normalize padding in these x64 D3D12 ABI structures. Never include
        // unused stack bytes in the stable recipe identity.
        if (kind == 8 && bytes.Length == 328)
        {
            for (var target = 0; target < 8; target++)
            {
                bytes
                    .AsSpan(
                        start: 8 + target * 40 + 37,
                        length: 3)
                    .Clear();
            }
        }
        else if (kind is 11 or 21 && bytes.Length is 52 or 56)
        {
            bytes
                .AsSpan(
                    start: 18,
                    length: 2)
                .Clear();
        }

        return new Part(
            Kind: kind,
            Data: bytes);
    }

    private static Part? Code(
        uint kind,
        D3D12_SHADER_BYTECODE code)
    {
        if (code.BytecodeLength == 0 && code.pShaderBytecode == null)
        {
            return null;
        }

        if (code.pShaderBytecode == null
            || code.BytecodeLength < 4
            || code.BytecodeLength > ComputePipelineRecipe.ShaderLimit)
        {
            throw new InvalidDataException(message: "Invalid native raster shader extent.");
        }

        var bytes = new ReadOnlySpan<byte>(
            pointer: code.pShaderBytecode,
            length: checked((int)code.BytecodeLength));

        if (!bytes.StartsWith(value: "DXBC"u8))
        {
            throw new InvalidDataException(message: "Non-DXBC host shader.");
        }

        return new Part(
            Kind: kind,
            Data: bytes.ToArray());
    }

    private static void AddCode(
        List<Part> parts,
        uint kind,
        D3D12_SHADER_BYTECODE code)
    {
        if (Code(
                kind: kind,
                code: code) is { } part)
        {
            parts.Add(item: part);
        }
    }

    private static Part Input(
        D3D12_INPUT_LAYOUT_DESC layout)
    {
        if (layout.NumElements > MaximumInputElements
            || (layout.NumElements != 0 && layout.pInputElementDescs == null))
        {
            throw new InvalidDataException(message: "Invalid native input layout.");
        }

        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(output: stream);
        writer.Write(value: layout.NumElements);

        for (var i = 0U; i < layout.NumElements; i++)
        {
            var element = layout.pInputElementDescs[i];

            if (element.SemanticName == null)
            {
                throw new InvalidDataException(message: "Null semantic name.");
            }

            var name = (byte*)element.SemanticName;
            var length = 0;

            while (length <= MaximumSemanticBytes && name[length] != 0)
            {
                if (name[length] is < 33 or > 126)
                {
                    throw new InvalidDataException(message: "Invalid semantic name.");
                }

                length++;
            }

            if (length == 0 || length > MaximumSemanticBytes)
            {
                throw new InvalidDataException(message: "Invalid semantic name extent.");
            }

            writer.Write(value: length);

            writer.Write(
                buffer: new ReadOnlySpan<byte>(
                    pointer: name,
                    length: length));

            writer.Write(value: element.SemanticIndex);
            writer.Write(value: (uint)element.Format);
            writer.Write(value: element.InputSlot);
            writer.Write(value: element.AlignedByteOffset);
            writer.Write(value: (uint)element.InputSlotClass);
            writer.Write(value: element.InstanceDataStepRate);
        }

        return new Part(
            Kind: 12,
            Data: stream.ToArray());
    }

    internal static byte[]? CaptureLegacy(
        D3D12_GRAPHICS_PIPELINE_STATE_DESC* desc,
        Func<nint, byte[]?> readRoot)
    {
        if (desc == null
            || desc->pRootSignature == null
            || desc->NumRenderTargets > 8
            || desc->StreamOutput.NumEntries != 0
            || desc->StreamOutput.NumStrides != 0
            || desc->StreamOutput.pSODeclaration != null
            || desc->StreamOutput.pBufferStrides != null
            || desc->StreamOutput.RasterizedStream != 0
            || desc->CachedPSO.pCachedBlob != null
            || desc->CachedPSO.CachedBlobSizeInBytes != 0)
        {
            return null;
        }

        var root = readRoot(arg: (nint)desc->pRootSignature);

        if (root is null)
        {
            return null;
        }

        var parts = new List<Part>
        {
            new(
                Kind: 0,
                Data: root)
        };

        AddCode(
            parts: parts,
            kind: 1,
            code: desc->VS);

        AddCode(
            parts: parts,
            kind: 2,
            code: desc->PS);

        AddCode(
            parts: parts,
            kind: 3,
            code: desc->DS);

        AddCode(
            parts: parts,
            kind: 4,
            code: desc->HS);

        AddCode(
            parts: parts,
            kind: 5,
            code: desc->GS);

        parts.Add(
            item: Fixed(
                kind: 8,
                value: desc->BlendState));

        parts.Add(
            item: Fixed(
                kind: 9,
                value: desc->SampleMask));

        parts.Add(
            item: Fixed(
                kind: 10,
                value: desc->RasterizerState));

        parts.Add(
            item: Fixed(
                kind: 11,
                value: desc->DepthStencilState));

        parts.Add(item: Input(layout: desc->InputLayout));

        parts.Add(
            item: Fixed(
                kind: 13,
                value: (uint)desc->IBStripCutValue));

        parts.Add(
            item: Fixed(
                kind: 14,
                value: (uint)desc->PrimitiveTopologyType));

        var formats = new D3D12_RT_FORMAT_ARRAY { NumRenderTargets = desc->NumRenderTargets };

        for (var i = 0; i < 8; i++)
        {
            formats.RTFormats[i] = desc->RTVFormats[i];
        }

        parts.Add(
            item: Fixed(
                kind: 15,
                value: formats));

        parts.Add(
            item: Fixed(
                kind: 16,
                value: (uint)desc->DSVFormat));

        parts.Add(
            item: Fixed(
                kind: 17,
                value: desc->SampleDesc));

        parts.Add(
            item: Fixed(
                kind: 18,
                value: desc->NodeMask));

        parts.Add(
            item: Fixed(
                kind: 20,
                value: (uint)desc->Flags));

        return Encode(
            mode: Legacy,
            parts: parts);
    }

    internal static byte[]? CaptureStream(
        D3D12_PIPELINE_STATE_STREAM_DESC* desc,
        Func<nint, byte[]?> readRoot,
        bool diagnostic)
    {
        if (nint.Size != 8
            || desc == null
            || desc->pPipelineStateSubobjectStream == null
            || desc->SizeInBytes == 0
            || desc->SizeInBytes > MaximumStreamBytes)
        {
            return null;
        }

        var stream = (byte*)desc->pPipelineStateSubobjectStream;
        var length = (int)desc->SizeInBytes;
        var offset = 0;
        var parts = new List<Part>();

        while (offset < length)
        {
            if (length - offset < 8 || parts.Count == 24)
            {
                return null;
            }

            var kind = *(uint*)(stream + offset);
            var pointer = kind is 0 or 12 || Shader(kind: kind);

            var start = pointer
                ? 8
                : 4;

            var size = kind switch
            {
                0 => sizeof(nint),
                12 => sizeof(D3D12_INPUT_LAYOUT_DESC),
                var _ when Shader(kind: kind) => sizeof(D3D12_SHADER_BYTECODE),
                var _ => FixedSize(kind: kind)
            };

            var extent = Align(length: start + size);

            if (size == 0 || extent > length - offset)
            {
                return null; // includes unknown pointer subobjects, cached PSO and SO
            }

            var data = stream + offset + start;

            if (kind == 0)
            {
                if (readRoot(arg: *(nint*)data) is not { } root)
                {
                    return null;
                }

                parts.Add(
                    item: new Part(
                        Kind: 0,
                        Data: root));
            }
            else if (Shader(kind: kind))
            {
                // Omitted stages are not meaningful entries in the canonical recipe.
                AddCode(
                    parts: parts,
                    kind: kind,
                    code: *(D3D12_SHADER_BYTECODE*)data);
            }
            else if (kind == 12)
            {
                parts.Add(item: Input(layout: *(D3D12_INPUT_LAYOUT_DESC*)data));
            }
            else
            {
                parts.Add(
                    item: FixedPart(
                        kind: kind,
                        data: new ReadOnlySpan<byte>(
                            pointer: data,
                            length: size)));
            }

            offset += extent;
        }

        return Encode(
            mode: diagnostic
                ? Diagnostic
                : Stream,
            parts: parts);
    }

    internal static int Align(
        int length)
    {
        return (length + 7) & ~7;
    }

    private static byte[]? Encode(
        int mode,
        List<Part> parts)
    {
        parts.Sort(comparison: static (a, b) => a.Kind.CompareTo(value: b.Kind));
        long size = 12;

        foreach (var part in parts)
        {
            size += 8L + part.Data.Length;
        }

        if (size > MaximumBytes)
        {
            return null;
        }

        using var stream = new MemoryStream(capacity: (int)size);
        using var writer = new BinaryWriter(output: stream);
        writer.Write(value: 1); // recipe schema
        writer.Write(value: mode);
        writer.Write(value: parts.Count);

        foreach (var part in parts)
        {
            writer.Write(value: part.Kind);
            writer.Write(value: part.Data.Length);
            writer.Write(buffer: part.Data);
        }

        var data = stream.ToArray();

        return TryDecode(
            bytes: data,
            mode: out var _,
            parts: out var _)
            ? data
            : null;
    }

    internal static bool TryDecode(
        byte[] bytes,
        out int mode,
        out Part[] parts)
    {
        mode = 0;
        parts = [];

        if (nint.Size != 8 || bytes.Length < 12 || bytes.Length > MaximumBytes)
        {
            return false;
        }

        var span = bytes.AsSpan();

        if (BinaryPrimitives.ReadInt32LittleEndian(source: span) != 1)
        {
            return false;
        }

        mode = BinaryPrimitives.ReadInt32LittleEndian(source: span[4..]);
        var count = BinaryPrimitives.ReadInt32LittleEndian(source: span[8..]);

        if (mode is not (Legacy or Stream or Diagnostic) || count is < 2 or > 24)
        {
            return false;
        }

        var list = new List<Part>(capacity: count);
        var offset = 12;
        uint seen = 0;

        for (var index = 0; index < count; index++)
        {
            if (bytes.Length - offset < 8)
            {
                return false;
            }

            var kind = BinaryPrimitives.ReadUInt32LittleEndian(source: span[offset..]);
            var length = BinaryPrimitives.ReadInt32LittleEndian(source: span[(offset + 4)..]);
            offset += 8;

            if (kind > 25 || (seen & (1U << (int)kind)) != 0 || length <= 0 || length > bytes.Length - offset)
            {
                return false;
            }

            var payload = span.Slice(
                start: offset,
                length: length);

            var valid = kind switch
            {
                0 => length > 4 && length <= ComputePipelineRecipe.RootLimit + 4,
                12 => ValidateInput(data: payload),
                var _ when Shader(kind: kind) => length <= ComputePipelineRecipe.ShaderLimit
                    && payload.StartsWith(value: "DXBC"u8),
                var _ => length == FixedSize(kind: kind) && length > 0
            };

            if (!valid)
            {
                return false;
            }

            if (kind == 15 && BinaryPrimitives.ReadUInt32LittleEndian(source: payload[32..]) > 8)
            {
                return false;
            }

            seen |= 1U << (int)kind;

            list.Add(
                item: new Part(
                    Kind: kind,
                    Data: payload.ToArray()));

            offset += length;
        }

        var mesh = (seen & (1U << 25)) != 0;
        const uint vertex = (1U << 1) | (1U << 3) | (1U << 4) | (1U << 5) | (1U << 12);

        const uint legacyRequired = (1U << 8)
            | (1U << 9)
            | (1U << 10)
            | (1U << 11)
            | (1U << 12)
            | (1U << 13)
            | (1U << 14)
            | (1U << 15)
            | (1U << 16)
            | (1U << 17)
            | (1U << 18)
            | (1U << 20);

        if (offset != bytes.Length
            || (seen & 1U) == 0
            || (mesh
                ? (seen & vertex) != 0
                : (seen & (1U << 1)) == 0 || (seen & (1U << 24)) != 0)
            || ((seen & (1U << 11)) != 0 && (seen & (1U << 21)) != 0)
            || (mode == Legacy && (mesh || (seen & legacyRequired) != legacyRequired || (seen & (1U << 21)) != 0)))
        {
            return false;
        }

        parts = list.ToArray();

        return true;
    }

    private static bool ValidateInput(
        ReadOnlySpan<byte> data)
    {
        if (data.Length < 4)
        {
            return false;
        }

        var count = BinaryPrimitives.ReadUInt32LittleEndian(source: data);

        if (count > MaximumInputElements)
        {
            return false;
        }

        var offset = 4;

        for (var i = 0U; i < count; i++)
        {
            if (data.Length - offset < 4)
            {
                return false;
            }

            var length = BinaryPrimitives.ReadInt32LittleEndian(source: data[offset..]);
            offset += 4;

            if (length is < 1 or > MaximumSemanticBytes || data.Length - offset < length + 24)
            {
                return false;
            }

            foreach (var b in data.Slice(
                         start: offset,
                         length: length))
            {
                if (b is < 33 or > 126)
                {
                    return false;
                }
            }

            offset += length + 24;
        }

        return offset == data.Length;
    }

    internal static D3D12_GRAPHICS_PIPELINE_STATE_DESC RestoreLegacy(
        Part[] parts,
        void* root,
        Arena arena)
    {
        var result = new D3D12_GRAPHICS_PIPELINE_STATE_DESC { pRootSignature = (ID3D12RootSignature*)root };

        foreach (var part in parts)
        {
            fixed (byte* data = part.Data)
            {
                switch (part.Kind)
                {
                    case 0: break;

                    case 1:

                        result.VS = RestoreCode(
                            part: part,
                            arena: arena); break;

                    case 2:

                        result.PS = RestoreCode(
                            part: part,
                            arena: arena); break;

                    case 3:

                        result.DS = RestoreCode(
                            part: part,
                            arena: arena); break;

                    case 4:

                        result.HS = RestoreCode(
                            part: part,
                            arena: arena); break;

                    case 5:

                        result.GS = RestoreCode(
                            part: part,
                            arena: arena); break;

                    case 8: result.BlendState = *(D3D12_BLEND_DESC*)data; break;

                    case 9: result.SampleMask = *(uint*)data; break;

                    case 10: result.RasterizerState = *(D3D12_RASTERIZER_DESC*)data; break;

                    case 11: result.DepthStencilState = *(D3D12_DEPTH_STENCIL_DESC*)data; break;

                    case 12: result.InputLayout = arena.RestoreInput(bytes: part.Data); break;

                    case 13: result.IBStripCutValue = *(D3D12_INDEX_BUFFER_STRIP_CUT_VALUE*)data; break;

                    case 14: result.PrimitiveTopologyType = *(D3D12_PRIMITIVE_TOPOLOGY_TYPE*)data; break;

                    case 15:

                        var formats = *(D3D12_RT_FORMAT_ARRAY*)data;
                        result.NumRenderTargets = formats.NumRenderTargets;

                        for (var i = 0; i < 8; i++)
                        {
                            result.RTVFormats[i] = formats.RTFormats[i];
                        }

                        break;

                    case 16: result.DSVFormat = *(DXGI_FORMAT*)data; break;

                    case 17: result.SampleDesc = *(DXGI_SAMPLE_DESC*)data; break;

                    case 18: result.NodeMask = *(uint*)data; break;

                    case 20: result.Flags = *(D3D12_PIPELINE_STATE_FLAGS*)data; break;

                    default: throw new InvalidDataException(message: "Invalid legacy PSO subobject.");
                }
            }
        }

        return result;
    }

    private static D3D12_SHADER_BYTECODE RestoreCode(
        Part part,
        Arena arena)
    {
        return new D3D12_SHADER_BYTECODE
            { pShaderBytecode = arena.Copy(bytes: part.Data), BytecodeLength = (nuint)part.Data.Length };
    }

    internal static D3D12_PIPELINE_STATE_STREAM_DESC RestoreStream(
        Part[] parts,
        void* root,
        Arena arena,
        byte[]? cached)
    {
        var stream = (byte*)arena.Allocate(size: MaximumStreamBytes + 24);
        var offset = 0;

        foreach (var part in parts)
        {
            var kind = part.Kind;
            var pointer = kind is 0 or 12 || Shader(kind: kind);

            var start = pointer
                ? 8
                : 4;

            var size = kind switch
            {
                0 => sizeof(nint), 12 => sizeof(D3D12_INPUT_LAYOUT_DESC),
                var _ when Shader(kind: kind) => sizeof(D3D12_SHADER_BYTECODE), var _ => FixedSize(kind: kind)
            };

            var extent = Align(length: start + size);

            if (size == 0 || extent > MaximumStreamBytes - offset)
            {
                throw new InvalidDataException(message: "Native PSO stream budget exceeded.");
            }

            *(uint*)(stream + offset) = kind;
            var target = stream + offset + start;

            if (kind == 0)
            {
                *(nint*)target = (nint)root;
            }
            else if (kind == 12)
            {
                *(D3D12_INPUT_LAYOUT_DESC*)target = arena.RestoreInput(bytes: part.Data);
            }
            else if (Shader(kind: kind))
            {
                *(D3D12_SHADER_BYTECODE*)target = RestoreCode(
                    part: part,
                    arena: arena);
            }
            else
            {
                part
                    .Data.AsSpan()
                    .CopyTo(
                        destination: new Span<byte>(
                            pointer: target,
                            length: size));
            }

            offset += extent;
        }

        if (cached is not null)
        {
            *(uint*)(stream + offset) = 19;

            *(D3D12_CACHED_PIPELINE_STATE*)(stream + offset + 8) = new D3D12_CACHED_PIPELINE_STATE
            {
                pCachedBlob = arena.Copy(bytes: cached), CachedBlobSizeInBytes = (nuint)cached.Length
            };

            offset += 24;
        }

        return new D3D12_PIPELINE_STATE_STREAM_DESC
            { pPipelineStateSubobjectStream = stream, SizeInBytes = (nuint)offset };
    }

    internal static void Verify()
    {
        // Actual pointer round-trip, without a native device. The synthetic DXBC
        // marker is not executable and never submitted to a GPU.
        byte[] root = [0, 0, 0, 0, 1];

        fixed (byte* code = "DXBCfixture"u8)
        {
            fixed (byte* name = "POSITION\0"u8)
            {
                var element = new D3D12_INPUT_ELEMENT_DESC
                    { SemanticName = (sbyte*)name, SemanticIndex = 3, AlignedByteOffset = 16 };

                var desc = new D3D12_GRAPHICS_PIPELINE_STATE_DESC
                {
                    pRootSignature = (ID3D12RootSignature*)1,
                    VS = new D3D12_SHADER_BYTECODE { pShaderBytecode = code, BytecodeLength = 11 },
                    InputLayout = new D3D12_INPUT_LAYOUT_DESC { pInputElementDescs = &element, NumElements = 1 },
                    SampleMask = uint.MaxValue, SampleDesc = new DXGI_SAMPLE_DESC { Count = 1 }
                };

                var recipe = CaptureLegacy(
                        desc: &desc,
                        readRoot: _ => root)
                    ?? throw new InvalidOperationException(message: "Raster recipe capture refused.");

                if (!TryDecode(
                        bytes: recipe,
                        mode: out var mode,
                        parts: out var parts)
                    || mode != Legacy)
                {
                    throw new InvalidOperationException(message: "Raster recipe decode refused.");
                }

                using var arena = new Arena();

                var restored = RestoreLegacy(
                    parts: parts,
                    root: (void*)2,
                    arena: arena);

                if (restored.pRootSignature != (ID3D12RootSignature*)2
                    || restored.SampleMask != uint.MaxValue
                    || restored.InputLayout.NumElements != 1
                    || restored.InputLayout.pInputElementDescs[0].SemanticIndex != 3
                    || !new ReadOnlySpan<byte>(
                        pointer: restored.VS.pShaderBytecode,
                        length: 11).SequenceEqual(other: "DXBCfixture"u8))
                {
                    throw new InvalidOperationException(message: "Raster recipe roundtrip failed.");
                }

                if (TryDecode(
                        bytes: recipe[..^1],
                        mode: out var _,
                        parts: out var _))
                {
                    throw new InvalidOperationException(message: "Truncated raster recipe accepted.");
                }
            }
        }
    }

    internal sealed record Part(
        uint Kind,
        byte[] Data);

    // Keeps all native pointers stable through exactly one CreatePipelineState call.
    internal sealed class Arena : IDisposable
    {
        private readonly List<nint> _allocations = new();

        public void Dispose()
        {
            foreach (var allocation in _allocations)
            {
                NativeMemory.Free(ptr: (void*)allocation);
            }

            _allocations.Clear();
        }

        internal void* Allocate(
            int size)
        {
            if (size <= 0)
            {
                throw new ArgumentOutOfRangeException(paramName: nameof(size));
            }

            var pointer = NativeMemory.AllocZeroed(byteCount: (nuint)size);

            if (pointer == null)
            {
                throw new OutOfMemoryException();
            }

            try
            {
                _allocations.Add(item: (nint)pointer);
            }
            catch
            {
                NativeMemory.Free(ptr: pointer);

                throw;
            }

            return pointer;
        }

        internal void* Copy(
            ReadOnlySpan<byte> bytes)
        {
            var data = Allocate(size: bytes.Length);

            bytes.CopyTo(
                destination: new Span<byte>(
                    pointer: data,
                    length: bytes.Length));

            return data;
        }

        internal D3D12_INPUT_LAYOUT_DESC RestoreInput(
            byte[] bytes)
        {
            if (!ValidateInput(data: bytes))
            {
                throw new InvalidDataException(message: "Invalid serialized input layout.");
            }

            using var stream = new MemoryStream(
                buffer: bytes,
                writable: false);

            using var reader = new BinaryReader(input: stream);
            var count = reader.ReadUInt32();

            if (count == 0)
            {
                return default(D3D12_INPUT_LAYOUT_DESC);
            }

            var elements
                = (D3D12_INPUT_ELEMENT_DESC*)Allocate(size: checked((int)count * sizeof(D3D12_INPUT_ELEMENT_DESC)));

            for (var index = 0U; index < count; index++)
            {
                var length = reader.ReadInt32();
                var name = (byte*)Allocate(size: length + 1);

                reader
                    .ReadBytes(count: length)
                    .AsSpan()
                    .CopyTo(
                        destination: new Span<byte>(
                            pointer: name,
                            length: length));

                elements[index] = new D3D12_INPUT_ELEMENT_DESC
                {
                    SemanticName = (sbyte*)name, SemanticIndex = reader.ReadUInt32(),
                    Format = (DXGI_FORMAT)reader.ReadUInt32(), InputSlot = reader.ReadUInt32(),
                    AlignedByteOffset = reader.ReadUInt32(),
                    InputSlotClass = (D3D12_INPUT_CLASSIFICATION)reader.ReadUInt32(),
                    InstanceDataStepRate = reader.ReadUInt32()
                };
            }

            return new D3D12_INPUT_LAYOUT_DESC { pInputElementDescs = elements, NumElements = count };
        }
    }
}
