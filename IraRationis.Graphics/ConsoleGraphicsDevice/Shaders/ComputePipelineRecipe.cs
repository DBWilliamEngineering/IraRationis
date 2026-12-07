using System.Buffers.Binary;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

// Pointer-free, versioned recipe for an already admitted host compute PSO.
// Guest pipeline state is never replayed as a native D3D12 descriptor.
internal static class ComputePipelineRecipe
{
    internal const int RootLimit = 256 * 1024;
    internal const int ShaderLimit = 16 * 1024 * 1024;
    internal const int HeaderBytes = 20;
    internal const int MaximumBytes = HeaderBytes + RootLimit + ShaderLimit;

    internal static byte[] Encode(uint rootNodes, uint nodes, uint flags,
        ReadOnlySpan<byte> root, ReadOnlySpan<byte> shader)
    {
        if (root.IsEmpty || root.Length > RootLimit || shader.Length > ShaderLimit
            || !shader.StartsWith("DXBC"u8))
        {
            throw new InvalidDataException("Invalid native compute recipe extent.");
        }

        var data = new byte[checked(HeaderBytes + root.Length + shader.Length)];
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(0), rootNodes);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(4), nodes);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(8), flags);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(12), root.Length);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(16), shader.Length);
        root.CopyTo(data.AsSpan(HeaderBytes));
        shader.CopyTo(data.AsSpan(HeaderBytes + root.Length));
        return data;
    }

    internal static bool TryDecode(ReadOnlySpan<byte> data, out uint rootNodes,
        out uint nodes, out uint flags, out int rootLength, out int shaderLength)
    {
        rootNodes = nodes = flags = 0;
        rootLength = shaderLength = 0;
        if (data.Length < HeaderBytes || data.Length > MaximumBytes)
        {
            return false;
        }

        rootLength = BinaryPrimitives.ReadInt32LittleEndian(data[12..]);
        shaderLength = BinaryPrimitives.ReadInt32LittleEndian(data[16..]);
        if (rootLength <= 0 || rootLength > RootLimit || shaderLength < 4
            || shaderLength > ShaderLimit || data.Length != HeaderBytes + rootLength + shaderLength
            || !data[(HeaderBytes + rootLength)..].StartsWith("DXBC"u8))
        {
            return false;
        }

        rootNodes = BinaryPrimitives.ReadUInt32LittleEndian(data);
        nodes = BinaryPrimitives.ReadUInt32LittleEndian(data[4..]);
        flags = BinaryPrimitives.ReadUInt32LittleEndian(data[8..]);
        return true;
    }

    internal static void Verify()
    {
        var recipe = Encode(3, 7, 0, [1, 2, 3], "DXBCfixture"u8);
        if (!TryDecode(recipe, out var rootNodes, out var nodes, out var flags,
                out var rootLength, out var shaderLength)
            || rootNodes != 3 || nodes != 7 || flags != 0 || rootLength != 3 || shaderLength != 11
            || TryDecode(recipe.AsSpan(0, recipe.Length - 1), out _, out _, out _, out _, out _))
        {
            throw new InvalidOperationException("Compute recipe serialization contract failed.");
        }

        BinaryPrimitives.WriteInt32LittleEndian(recipe.AsSpan(12), int.MaxValue);
        if (TryDecode(recipe, out _, out _, out _, out _, out _))
        {
            throw new InvalidOperationException("Oversized compute recipe accepted.");
        }
    }
}
