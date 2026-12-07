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
    internal sealed record Part(uint Kind, byte[] Data);

    private static bool Shader(uint kind)
    {
        return kind is 1 or 2 or 3 or 4 or 5 or 24 or 25;
    }

    private static int FixedSize(uint kind)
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
            _ => 0
        };
    }

    private static Part Fixed<T>(uint kind, T value) where T : unmanaged
    {
        return FixedPart(kind, new ReadOnlySpan<byte>(&value, sizeof(T)));
    }

    private static Part FixedPart(uint kind, ReadOnlySpan<byte> data)
    {
        var bytes = data.ToArray();
        // Normalize padding in these x64 D3D12 ABI structures. Never include
        // unused stack bytes in the stable recipe identity.
        if (kind == 8 && bytes.Length == 328)
        {
            for (var target = 0; target < 8; target++)
            {
                bytes.AsSpan(8 + target * 40 + 37, 3).Clear();
            }
        }
        else if ((kind is 11 or 21) && (bytes.Length is 52 or 56))
        {
            bytes.AsSpan(18, 2).Clear();
        }
        return new Part(kind, bytes);
    }

    private static Part? Code(uint kind, D3D12_SHADER_BYTECODE code)
    {
        if (code.BytecodeLength == 0 && code.pShaderBytecode == null)
        {
            return null;
        }

        if (code.pShaderBytecode == null || code.BytecodeLength < 4
            || code.BytecodeLength > ComputePipelineRecipe.ShaderLimit)
        {
            throw new InvalidDataException("Invalid native raster shader extent.");
        }

        var bytes = new ReadOnlySpan<byte>(code.pShaderBytecode, checked((int)code.BytecodeLength));
        if (!bytes.StartsWith("DXBC"u8))
        {
            throw new InvalidDataException("Non-DXBC host shader.");
        }

        return new Part(kind, bytes.ToArray());
    }

    private static void AddCode(List<Part> parts, uint kind, D3D12_SHADER_BYTECODE code)
    {
        if (Code(kind, code) is { } part)
        {
            parts.Add(part);
        }
    }

    private static Part Input(D3D12_INPUT_LAYOUT_DESC layout)
    {
        if (layout.NumElements > MaximumInputElements
            || (layout.NumElements != 0 && layout.pInputElementDescs == null))
        {
            throw new InvalidDataException("Invalid native input layout.");
        }

        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(layout.NumElements);
        for (var i = 0U; i < layout.NumElements; i++)
        {
            var element = layout.pInputElementDescs[i];
            if (element.SemanticName == null)
            {
                throw new InvalidDataException("Null semantic name.");
            }

            var name = (byte*)element.SemanticName;
            var length = 0;
            while (length <= MaximumSemanticBytes && name[length] != 0)
            {
                if (name[length] is < 33 or > 126)
                {
                    throw new InvalidDataException("Invalid semantic name.");
                }

                length++;
            }

            if (length == 0 || length > MaximumSemanticBytes)
            {
                throw new InvalidDataException("Invalid semantic name extent.");
            }

            writer.Write(length);
            writer.Write(new ReadOnlySpan<byte>(name, length));
            writer.Write(element.SemanticIndex);
            writer.Write((uint)element.Format);
            writer.Write(element.InputSlot);
            writer.Write(element.AlignedByteOffset);
            writer.Write((uint)element.InputSlotClass);
            writer.Write(element.InstanceDataStepRate);
        }

        return new Part(12, stream.ToArray());
    }

    internal static byte[]? CaptureLegacy(D3D12_GRAPHICS_PIPELINE_STATE_DESC* desc,
        Func<nint, byte[]?> readRoot)
    {
        if (desc == null || desc->pRootSignature == null || desc->NumRenderTargets > 8
            || desc->StreamOutput.NumEntries != 0 || desc->StreamOutput.NumStrides != 0
            || desc->StreamOutput.pSODeclaration != null || desc->StreamOutput.pBufferStrides != null
            || desc->StreamOutput.RasterizedStream != 0
            || desc->CachedPSO.pCachedBlob != null || desc->CachedPSO.CachedBlobSizeInBytes != 0)
        {
            return null;
        }

        var root = readRoot((nint)desc->pRootSignature);
        if (root is null)
        {
            return null;
        }

        var parts = new List<Part> { new(0, root) };
        AddCode(parts, 1, desc->VS);
        AddCode(parts, 2, desc->PS);
        AddCode(parts, 3, desc->DS);
        AddCode(parts, 4, desc->HS);
        AddCode(parts, 5, desc->GS);
        parts.Add(Fixed(8, desc->BlendState));
        parts.Add(Fixed(9, desc->SampleMask));
        parts.Add(Fixed(10, desc->RasterizerState));
        parts.Add(Fixed(11, desc->DepthStencilState));
        parts.Add(Input(desc->InputLayout));
        parts.Add(Fixed(13, (uint)desc->IBStripCutValue));
        parts.Add(Fixed(14, (uint)desc->PrimitiveTopologyType));
        var formats = new D3D12_RT_FORMAT_ARRAY { NumRenderTargets = desc->NumRenderTargets };
        for (var i = 0; i < 8; i++)
        {
            formats.RTFormats[i] = desc->RTVFormats[i];
        }
        parts.Add(Fixed(15, formats));
        parts.Add(Fixed(16, (uint)desc->DSVFormat));
        parts.Add(Fixed(17, desc->SampleDesc));
        parts.Add(Fixed(18, desc->NodeMask));
        parts.Add(Fixed(20, (uint)desc->Flags));
        return Encode(Legacy, parts);
    }

    internal static byte[]? CaptureStream(D3D12_PIPELINE_STATE_STREAM_DESC* desc,
        Func<nint, byte[]?> readRoot, bool diagnostic)
    {
        if (IntPtr.Size != 8 || desc == null || desc->pPipelineStateSubobjectStream == null
            || desc->SizeInBytes == 0 || desc->SizeInBytes > MaximumStreamBytes)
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
            var pointer = kind is 0 or 12 || Shader(kind);
            var start = pointer ? 8 : 4;
            var size = kind switch
            {
                0 => sizeof(nint),
                12 => sizeof(D3D12_INPUT_LAYOUT_DESC),
                _ when Shader(kind) => sizeof(D3D12_SHADER_BYTECODE),
                _ => FixedSize(kind)
            };
            var extent = Align(start + size);
            if (size == 0 || extent > length - offset)
            {
                return null; // includes unknown pointer subobjects, cached PSO and SO
            }

            var data = stream + offset + start;
            if (kind == 0)
            {
                if (readRoot(*(nint*)data) is not { } root)
                {
                    return null;
                }
                parts.Add(new Part(0, root));
            }
            else if (Shader(kind))
            {
                // Omitted stages are not meaningful entries in the canonical recipe.
                AddCode(parts, kind, *(D3D12_SHADER_BYTECODE*)data);
            }
            else if (kind == 12)
            {
                parts.Add(Input(*(D3D12_INPUT_LAYOUT_DESC*)data));
            }
            else
            {
                parts.Add(FixedPart(kind, new ReadOnlySpan<byte>(data, size)));
            }
            offset += extent;
        }

        return Encode(diagnostic ? Diagnostic : Stream, parts);
    }

    internal static int Align(int length)
    {
        return (length + 7) & ~7;
    }

    private static byte[]? Encode(int mode, List<Part> parts)
    {
        parts.Sort(static (a, b) => a.Kind.CompareTo(b.Kind));
        long size = 12;
        foreach (var part in parts)
        {
            size += 8L + part.Data.Length;
        }
        if (size > MaximumBytes)
        {
            return null;
        }

        using var stream = new MemoryStream((int)size);
        using var writer = new BinaryWriter(stream);
        writer.Write(1); // recipe schema
        writer.Write(mode);
        writer.Write(parts.Count);
        foreach (var part in parts)
        {
            writer.Write(part.Kind);
            writer.Write(part.Data.Length);
            writer.Write(part.Data);
        }
        var data = stream.ToArray();
        return TryDecode(data, out _, out _) ? data : null;
    }

    internal static bool TryDecode(byte[] bytes, out int mode, out Part[] parts)
    {
        mode = 0;
        parts = [];
        if (IntPtr.Size != 8 || bytes.Length < 12 || bytes.Length > MaximumBytes)
        {
            return false;
        }
        var span = bytes.AsSpan();
        if (BinaryPrimitives.ReadInt32LittleEndian(span) != 1)
        {
            return false;
        }
        mode = BinaryPrimitives.ReadInt32LittleEndian(span[4..]);
        var count = BinaryPrimitives.ReadInt32LittleEndian(span[8..]);
        if (mode is not (Legacy or Stream or Diagnostic) || count is < 2 or > 24)
        {
            return false;
        }
        var list = new List<Part>(count);
        var offset = 12;
        uint seen = 0;
        for (var index = 0; index < count; index++)
        {
            if (bytes.Length - offset < 8)
            {
                return false;
            }
            var kind = BinaryPrimitives.ReadUInt32LittleEndian(span[offset..]);
            var length = BinaryPrimitives.ReadInt32LittleEndian(span[(offset + 4)..]);
            offset += 8;
            if (kind > 25 || (seen & (1U << (int)kind)) != 0 || length <= 0 || length > bytes.Length - offset)
            {
                return false;
            }
            var payload = span.Slice(offset, length);
            var valid = kind switch
            {
                0 => length > 4 && length <= ComputePipelineRecipe.RootLimit + 4,
                12 => ValidateInput(payload),
                _ when Shader(kind) => length <= ComputePipelineRecipe.ShaderLimit && payload.StartsWith("DXBC"u8),
                _ => length == FixedSize(kind) && length > 0
            };
            if (!valid)
            {
                return false;
            }
            if (kind == 15 && BinaryPrimitives.ReadUInt32LittleEndian(payload[32..]) > 8)
            {
                return false;
            }
            seen |= 1U << (int)kind;
            list.Add(new Part(kind, payload.ToArray()));
            offset += length;
        }
        var mesh = (seen & (1U << 25)) != 0;
        const uint vertex = (1U << 1) | (1U << 3) | (1U << 4) | (1U << 5) | (1U << 12);
        const uint legacyRequired = (1U << 8) | (1U << 9) | (1U << 10) | (1U << 11)
            | (1U << 12) | (1U << 13) | (1U << 14) | (1U << 15) | (1U << 16) | (1U << 17) | (1U << 18) | (1U << 20);
        if (offset != bytes.Length || (seen & 1U) == 0
            || (mesh ? (seen & vertex) != 0 : (seen & (1U << 1)) == 0 || (seen & (1U << 24)) != 0)
            || (seen & (1U << 11)) != 0 && (seen & (1U << 21)) != 0
            || mode == Legacy && (mesh || (seen & legacyRequired) != legacyRequired || (seen & (1U << 21)) != 0))
        {
            return false;
        }
        parts = list.ToArray();
        return true;
    }

    private static bool ValidateInput(ReadOnlySpan<byte> data)
    {
        if (data.Length < 4)
        {
            return false;
        }
        var count = BinaryPrimitives.ReadUInt32LittleEndian(data);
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
            var length = BinaryPrimitives.ReadInt32LittleEndian(data[offset..]);
            offset += 4;
            if (length is < 1 or > MaximumSemanticBytes || data.Length - offset < length + 24)
            {
                return false;
            }
            foreach (var b in data.Slice(offset, length))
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

    // Keeps all native pointers stable through exactly one CreatePipelineState call.
    internal sealed class Arena : IDisposable
    {
        private readonly List<nint> _allocations = new();
        internal void* Allocate(int size)
        {
            if (size <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(size));
            }
            var pointer = NativeMemory.AllocZeroed((nuint)size);
            if (pointer == null)
            {
                throw new OutOfMemoryException();
            }
            try { _allocations.Add((nint)pointer); }
            catch { NativeMemory.Free(pointer); throw; }
            return pointer;
        }
        internal void* Copy(ReadOnlySpan<byte> bytes)
        {
            var data = Allocate(bytes.Length);
            bytes.CopyTo(new Span<byte>(data, bytes.Length));
            return data;
        }
        internal D3D12_INPUT_LAYOUT_DESC RestoreInput(byte[] bytes)
        {
            if (!ValidateInput(bytes))
            {
                throw new InvalidDataException("Invalid serialized input layout.");
            }
            using var stream = new MemoryStream(bytes, writable: false);
            using var reader = new BinaryReader(stream);
            var count = reader.ReadUInt32();
            if (count == 0)
            {
                return default;
            }
            var elements = (D3D12_INPUT_ELEMENT_DESC*)Allocate(checked((int)count * sizeof(D3D12_INPUT_ELEMENT_DESC)));
            for (var index = 0U; index < count; index++)
            {
                var length = reader.ReadInt32();
                var name = (byte*)Allocate(length + 1);
                reader.ReadBytes(length).AsSpan().CopyTo(new Span<byte>(name, length));
                elements[index] = new D3D12_INPUT_ELEMENT_DESC
                {
                    SemanticName = (sbyte*)name, SemanticIndex = reader.ReadUInt32(),
                    Format = (DXGI_FORMAT)reader.ReadUInt32(), InputSlot = reader.ReadUInt32(),
                    AlignedByteOffset = reader.ReadUInt32(), InputSlotClass = (D3D12_INPUT_CLASSIFICATION)reader.ReadUInt32(),
                    InstanceDataStepRate = reader.ReadUInt32()
                };
            }
            return new D3D12_INPUT_LAYOUT_DESC { pInputElementDescs = elements, NumElements = count };
        }
        public void Dispose()
        {
            foreach (var allocation in _allocations)
            {
                NativeMemory.Free((void*)allocation);
            }
            _allocations.Clear();
        }
    }

    internal static D3D12_GRAPHICS_PIPELINE_STATE_DESC RestoreLegacy(Part[] parts, void* root, Arena arena)
    {
        var result = new D3D12_GRAPHICS_PIPELINE_STATE_DESC { pRootSignature = (ID3D12RootSignature*)root };
        foreach (var part in parts)
        {
            fixed (byte* data = part.Data)
            {
                switch (part.Kind)
                {
                    case 0: break;
                    case 1: result.VS = RestoreCode(part, arena); break;
                    case 2: result.PS = RestoreCode(part, arena); break;
                    case 3: result.DS = RestoreCode(part, arena); break;
                    case 4: result.HS = RestoreCode(part, arena); break;
                    case 5: result.GS = RestoreCode(part, arena); break;
                    case 8: result.BlendState = *(D3D12_BLEND_DESC*)data; break;
                    case 9: result.SampleMask = *(uint*)data; break;
                    case 10: result.RasterizerState = *(D3D12_RASTERIZER_DESC*)data; break;
                    case 11: result.DepthStencilState = *(D3D12_DEPTH_STENCIL_DESC*)data; break;
                    case 12: result.InputLayout = arena.RestoreInput(part.Data); break;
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
                    default: throw new InvalidDataException("Invalid legacy PSO subobject.");
                }
            }
        }
        return result;
    }

    private static D3D12_SHADER_BYTECODE RestoreCode(Part part, Arena arena)
    {
        return new D3D12_SHADER_BYTECODE { pShaderBytecode = arena.Copy(part.Data), BytecodeLength = (nuint)part.Data.Length };
    }

    internal static D3D12_PIPELINE_STATE_STREAM_DESC RestoreStream(Part[] parts, void* root, Arena arena, byte[]? cached)
    {
        var stream = (byte*)arena.Allocate(MaximumStreamBytes + 24);
        var offset = 0;
        foreach (var part in parts)
        {
            var kind = part.Kind;
            var pointer = kind is 0 or 12 || Shader(kind);
            var start = pointer ? 8 : 4;
            var size = kind switch
            {
                0 => sizeof(nint), 12 => sizeof(D3D12_INPUT_LAYOUT_DESC),
                _ when Shader(kind) => sizeof(D3D12_SHADER_BYTECODE), _ => FixedSize(kind)
            };
            var extent = Align(start + size);
            if (size == 0 || extent > MaximumStreamBytes - offset)
            {
                throw new InvalidDataException("Native PSO stream budget exceeded.");
            }
            *(uint*)(stream + offset) = kind;
            var target = stream + offset + start;
            if (kind == 0) { *(nint*)target = (nint)root; }
            else if (kind == 12) { *(D3D12_INPUT_LAYOUT_DESC*)target = arena.RestoreInput(part.Data); }
            else if (Shader(kind)) { *(D3D12_SHADER_BYTECODE*)target = RestoreCode(part, arena); }
            else { part.Data.AsSpan().CopyTo(new Span<byte>(target, size)); }
            offset += extent;
        }
        if (cached is not null)
        {
            *(uint*)(stream + offset) = 19;
            *(D3D12_CACHED_PIPELINE_STATE*)(stream + offset + 8) = new D3D12_CACHED_PIPELINE_STATE
            {
                pCachedBlob = arena.Copy(cached), CachedBlobSizeInBytes = (nuint)cached.Length
            };
            offset += 24;
        }
        return new D3D12_PIPELINE_STATE_STREAM_DESC { pPipelineStateSubobjectStream = stream, SizeInBytes = (nuint)offset };
    }

    internal static void Verify()
    {
        // Actual pointer round-trip, without a native device. The synthetic DXBC
        // marker is not executable and never submitted to a GPU.
        byte[] root = [0, 0, 0, 0, 1];
        fixed (byte* code = "DXBCfixture"u8)
        fixed (byte* name = "POSITION\0"u8)
        {
            var element = new D3D12_INPUT_ELEMENT_DESC { SemanticName = (sbyte*)name, SemanticIndex = 3, AlignedByteOffset = 16 };
            var desc = new D3D12_GRAPHICS_PIPELINE_STATE_DESC
            {
                pRootSignature = (ID3D12RootSignature*)1,
                VS = new D3D12_SHADER_BYTECODE { pShaderBytecode = code, BytecodeLength = 11 },
                InputLayout = new D3D12_INPUT_LAYOUT_DESC { pInputElementDescs = &element, NumElements = 1 },
                SampleMask = uint.MaxValue, SampleDesc = new DXGI_SAMPLE_DESC { Count = 1 }
            };
            var recipe = CaptureLegacy(&desc, _ => root) ?? throw new InvalidOperationException("Raster recipe capture refused.");
            if (!TryDecode(recipe, out var mode, out var parts) || mode != Legacy)
            {
                throw new InvalidOperationException("Raster recipe decode refused.");
            }
            using var arena = new Arena();
            var restored = RestoreLegacy(parts, (void*)2, arena);
            if (restored.pRootSignature != (ID3D12RootSignature*)2 || restored.SampleMask != uint.MaxValue
                || restored.InputLayout.NumElements != 1 || restored.InputLayout.pInputElementDescs[0].SemanticIndex != 3
                || !new ReadOnlySpan<byte>(restored.VS.pShaderBytecode, 11).SequenceEqual("DXBCfixture"u8))
            {
                throw new InvalidOperationException("Raster recipe roundtrip failed.");
            }
            if (TryDecode(recipe[..^1], out _, out _))
            {
                throw new InvalidOperationException("Truncated raster recipe accepted.");
            }
        }
    }
}
