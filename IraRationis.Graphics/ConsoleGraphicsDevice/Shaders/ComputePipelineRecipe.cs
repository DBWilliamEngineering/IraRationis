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

    internal static byte[] Encode(
        uint rootNodes,
        uint nodes,
        uint flags,
        ReadOnlySpan<byte> root,
        ReadOnlySpan<byte> shader)
    {
        if (root.IsEmpty
            || root.Length > RootLimit
            || shader.Length > ShaderLimit
            || !shader.StartsWith(value: "DXBC"u8))
        {
            throw new InvalidDataException(message: "Invalid native compute recipe extent.");
        }

        var data = new byte[checked(HeaderBytes + root.Length + shader.Length)];

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: data.AsSpan(start: 0),
            value: rootNodes);

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: data.AsSpan(start: 4),
            value: nodes);

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: data.AsSpan(start: 8),
            value: flags);

        BinaryPrimitives.WriteInt32LittleEndian(
            destination: data.AsSpan(start: 12),
            value: root.Length);

        BinaryPrimitives.WriteInt32LittleEndian(
            destination: data.AsSpan(start: 16),
            value: shader.Length);

        root.CopyTo(destination: data.AsSpan(start: HeaderBytes));
        shader.CopyTo(destination: data.AsSpan(start: HeaderBytes + root.Length));

        return data;
    }

    internal static bool TryDecode(
        ReadOnlySpan<byte> data,
        out uint rootNodes,
        out uint nodes,
        out uint flags,
        out int rootLength,
        out int shaderLength)
    {
        rootNodes = nodes = flags = 0;
        rootLength = shaderLength = 0;

        if (data.Length < HeaderBytes || data.Length > MaximumBytes)
        {
            return false;
        }

        rootLength = BinaryPrimitives.ReadInt32LittleEndian(source: data[12..]);
        shaderLength = BinaryPrimitives.ReadInt32LittleEndian(source: data[16..]);

        if (rootLength <= 0
            || rootLength > RootLimit
            || shaderLength < 4
            || shaderLength > ShaderLimit
            || data.Length != HeaderBytes + rootLength + shaderLength
            || !data[(HeaderBytes + rootLength)..]
                .StartsWith(value: "DXBC"u8))
        {
            return false;
        }

        rootNodes = BinaryPrimitives.ReadUInt32LittleEndian(source: data);
        nodes = BinaryPrimitives.ReadUInt32LittleEndian(source: data[4..]);
        flags = BinaryPrimitives.ReadUInt32LittleEndian(source: data[8..]);

        return true;
    }

    internal static void Verify()
    {
        var recipe = Encode(
            rootNodes: 3,
            nodes: 7,
            flags: 0,
            root: [1, 2, 3],
            shader: "DXBCfixture"u8);

        if (!TryDecode(
                data: recipe,
                rootNodes: out var rootNodes,
                nodes: out var nodes,
                flags: out var flags,
                rootLength: out var rootLength,
                shaderLength: out var shaderLength)
            || rootNodes != 3
            || nodes != 7
            || flags != 0
            || rootLength != 3
            || shaderLength != 11
            || TryDecode(
                data: recipe.AsSpan(
                    start: 0,
                    length: recipe.Length - 1),
                rootNodes: out var _,
                nodes: out var _,
                flags: out var _,
                rootLength: out var _,
                shaderLength: out var _))
        {
            throw new InvalidOperationException(message: "Compute recipe serialization contract failed.");
        }

        BinaryPrimitives.WriteInt32LittleEndian(
            destination: recipe.AsSpan(start: 12),
            value: int.MaxValue);

        if (TryDecode(
                data: recipe,
                rootNodes: out var _,
                nodes: out var _,
                flags: out var _,
                rootLength: out var _,
                shaderLength: out var _))
        {
            throw new InvalidOperationException(message: "Oversized compute recipe accepted.");
        }
    }
}
