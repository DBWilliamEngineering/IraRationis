// /*
//  * @file TextureStripDepthPolicy.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Textures\TextureStripDepthPolicy.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using System.Buffers.Binary;
using IraRationis.Graphics.Shaders.Models;

namespace IraRationis.Graphics.Textures;

internal static class TextureStripDepthPolicy
{
    internal static bool TryNormalize(
        GraphicsPipelineMetadata metadata,
        out GraphicsPipelineMetadata normalized)
    {
        normalized = metadata;

        var depth = metadata
            .State.Where(predicate: static record => record.Kind == 21)
            .ToArray();

        var format = metadata
            .State.Where(predicate: static record => record.Kind == 16)
            .ToArray();

        if (depth.Length != 1
            || format.Length != 1
            || depth[0].Bytes.Length != 64
            || format[0].Bytes.Length != 8
            || ReadWord(
                bytes: depth[0].Bytes,
                offset: 0)
            != 21
            || ReadWord(
                bytes: format[0].Bytes,
                offset: 0)
            != 16
            || ReadWord(
                bytes: depth[0].Bytes,
                offset: 4)
            != 0
            || ReadWord(
                bytes: depth[0].Bytes,
                offset: 8)
            != 0
            || ReadWord(
                bytes: depth[0].Bytes,
                offset: 16)
            != 0
            || ReadWord(
                bytes: depth[0].Bytes,
                offset: 56)
            != 0
            || ReadWord(
                bytes: format[0].Bytes,
                offset: 4) is not (0 or 20))
        {
            return false;
        }

        if (ReadWord(
                bytes: format[0].Bytes,
                offset: 4)
            == 0)
        {
            return true;
        }

        // Do not mutate the guest PSO, or its shared-cache identity. The host
        // has no DSV bound for this fully depth/stencil-inactive shader.
        var hostFormat = (byte[])format[0]
            .Bytes.Clone();

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: hostFormat.AsSpan(start: 4),
            value: 0);

        var records = metadata
            .State.Select(
                selector: record => record.Kind == 16
                    ? new PipelineStateRecord(
                        Kind: 16,
                        Bytes: hostFormat)
                    : record)
            .ToList();

        normalized = metadata with { State = records };

        return true;
    }

    private static uint ReadWord(
        byte[] bytes,
        int offset)
    {
        return BinaryPrimitives.ReadUInt32LittleEndian(source: bytes.AsSpan(start: offset));
    }
}
