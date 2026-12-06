// /*
//  * @file OrdinaryEntityMaskPipeline.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Shaders\OrdinaryEntityMaskPipeline.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using System.Buffers.Binary;
using IraRationis.Graphics.Drawing.Models;
using IraRationis.Graphics.Shaders.Models;
using IraRationis.Shaders.Raster;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static partial class ConsoleGraphicsDevice
{
    private static bool IsOrdinaryEntityMaskPipeline(
        nint root,
        List<PipelineShader> shaders,
        List<PipelineStateRecord> records,
        bool stream,
        bool complete,
        VertexInputElement[]? input)
    {
        // Do the inexpensive stage identity checks before inspecting any root or state.
        return stream
            && complete
            && input is null or { Length: 0 }
            && shaders.Count == 2
            && shaders.Any(
                predicate: static shader =>
                    shader.Stage == 1 && shader.Hash == EntityMaskClearDepthCompiler.VertexContainerHash)
            && shaders.Any(
                predicate: static shader =>
                    shader.Stage == 2 && shader.Hash == EntityMaskClearDepthCompiler.PixelContainerHash)
            && MatchesEntityMaskRoot(root: root)
            && MatchesOrdinaryEntityMaskState(records: records);
    }

    private static bool MatchesOrdinaryEntityMaskState(
        List<PipelineStateRecord> records)
    {
        if (records.Count != 8)
        {
            return false;
        }

        var blend = Find(
            kind: 8,
            size: 336);

        var mask = Find(
            kind: 9,
            size: 8);

        var raster = Find(
            kind: 10,
            size: 48);

        var topology = Find(
            kind: 14,
            size: 8);

        var targets = Find(
            kind: 15,
            size: 40);

        var depthFormat = Find(
            kind: 16,
            size: 8);

        var samples = Find(
            kind: 17,
            size: 16);

        var depth = Find(
            kind: 21,
            size: 64);

        if (blend == null
            || mask == null
            || raster == null
            || topology == null
            || targets == null
            || depthFormat == null
            || samples == null
            || depth == null)
        {
            return false;
        }

        // The existing verified host shader writes all three attachments unconditionally.
        // Disabled blend factors and unused slots are irrelevant; enabled operations are not.
        if (EntityMaskStateWord(
                bytes: blend,
                offset: 4)
            != 0
            || EntityMaskStateWord(
                bytes: blend,
                offset: 8)
            > 1)
        {
            return false;
        }

        for (var target = 0;
             target
             < (EntityMaskStateWord(
                     bytes: blend,
                     offset: 8)
                 == 0
                     ? 1
                     : 3);
             target++)
        {
            var at = 12 + target * 40;

            if (EntityMaskStateWord(
                    bytes: blend,
                    offset: at)
                != 0
                || EntityMaskStateWord(
                    bytes: blend,
                    offset: at + 4)
                != 0
                || blend[at + 36] != 15)
            {
                return false;
            }
        }

        if (EntityMaskStateWord(
                bytes: mask,
                offset: 4)
            != uint.MaxValue
            || EntityMaskStateWord(
                bytes: topology,
                offset: 4)
            != 3
            || EntityMaskStateWord(
                bytes: samples,
                offset: 4)
            != 1
            || EntityMaskStateWord(
                bytes: samples,
                offset: 8)
            != 0
            || EntityMaskStateWord(
                bytes: targets,
                offset: 4)
            != 28
            || EntityMaskStateWord(
                bytes: targets,
                offset: 8)
            != 49
            || EntityMaskStateWord(
                bytes: targets,
                offset: 12)
            != 28
            || targets
                .AsSpan(
                    start: 16,
                    length: 20)
                .ContainsAnyExcept(value: (byte)0)
            || EntityMaskStateWord(
                bytes: targets,
                offset: 36)
            != 3
            || EntityMaskStateWord(
                bytes: depthFormat,
                offset: 4)
            != 20)
        {
            return false;
        }

        // Solid, no cull, no depth bias, depth clipping, no multisample or conservative raster.
        // Winding does not affect this pass: both stencil faces have identical operations.
        if (EntityMaskStateWord(
                bytes: raster,
                offset: 4)
            != 3
            || EntityMaskStateWord(
                bytes: raster,
                offset: 8)
            != 1
            || EntityMaskStateWord(
                bytes: raster,
                offset: 12)
            > 1
            || EntityMaskStateWord(
                bytes: raster,
                offset: 16)
            != 0
            || EntityMaskStateWord(
                bytes: raster,
                offset: 20)
            != 0
            || EntityMaskStateWord(
                bytes: raster,
                offset: 24)
            != 0
            || EntityMaskStateWord(
                bytes: raster,
                offset: 28)
            != 1
            || EntityMaskStateWord(
                bytes: raster,
                offset: 32)
            != 0
            || EntityMaskStateWord(
                bytes: raster,
                offset: 36)
            != 0
            || EntityMaskStateWord(
                bytes: raster,
                offset: 40)
            != 0
            || EntityMaskStateWord(
                bytes: raster,
                offset: 44)
            != 0)
        {
            return false;
        }

        // Depth ALWAYS/write all, stencil KEEP/KEEP/ZERO/ALWAYS, both masks 0xff.
        // Do not admit depth bounds, different comparisons, or stencil suppression.
        return EntityMaskStateWord(
                bytes: depth,
                offset: 4)
            == 1
            && EntityMaskStateWord(
                bytes: depth,
                offset: 8)
            == 1
            && EntityMaskStateWord(
                bytes: depth,
                offset: 12)
            == 8
            && EntityMaskStateWord(
                bytes: depth,
                offset: 16)
            == 1
            && depth[20] == 255
            && depth[21] == 255
            && Face(at: 24)
            && Face(at: 40)
            && EntityMaskStateWord(
                bytes: depth,
                offset: 56)
            == 0;

        byte[]? Find(
            uint kind,
            int size)
        {
            byte[]? result = null;

            foreach (var record in records)
            {
                if (record.Kind != kind)
                {
                    continue;
                }

                if (result != null
                    || record.Bytes.Length != size
                    || EntityMaskStateWord(
                        bytes: record.Bytes,
                        offset: 0)
                    != kind)
                {
                    return null;
                }

                result = record.Bytes;
            }

            return result;
        }

        bool Face(
            int at)
        {
            return EntityMaskStateWord(
                    bytes: depth!,
                    offset: at)
                == 1
                && EntityMaskStateWord(
                    bytes: depth!,
                    offset: at + 4)
                == 1
                && EntityMaskStateWord(
                    bytes: depth!,
                    offset: at + 8)
                == 2
                && EntityMaskStateWord(
                    bytes: depth!,
                    offset: at + 12)
                == 8;
        }
    }

    private static uint EntityMaskStateWord(
        ReadOnlySpan<byte> bytes,
        int offset)
    {
        return BinaryPrimitives.ReadUInt32LittleEndian(source: bytes[offset..]);
    }

    private static void VerifyOrdinaryEntityMaskState()
    {
        var records = new List<PipelineStateRecord>();

        byte[] Add(
            uint kind,
            int size,
            params (int Offset, uint Value)[] words)
        {
            var bytes = new byte[size];

            BinaryPrimitives.WriteUInt32LittleEndian(
                destination: bytes,
                value: kind);

            foreach ((var offset, var value) in words)
            {
                BinaryPrimitives.WriteUInt32LittleEndian(
                    destination: bytes.AsSpan(start: offset),
                    value: value);
            }

            records.Add(
                item: new PipelineStateRecord(
                    Kind: kind,
                    Bytes: bytes));

            return bytes;
        }

        var blend = Add(
            kind: 8,
            size: 336);

        blend[48] = 15;

        Add(
            kind: 9,
            size: 8,
            (4, uint.MaxValue));

        Add(
            kind: 10,
            size: 48,
            (4, 3),
            (8, 1),
            (28, 1));

        Add(
            kind: 14,
            size: 8,
            (4, 3));

        Add(
            kind: 15,
            size: 40,
            (4, 28),
            (8, 49),
            (12, 28),
            (36, 3));

        Add(
            kind: 16,
            size: 8,
            (4, 20));

        Add(
            kind: 17,
            size: 16,
            (4, 1));

        var depth = Add(
            kind: 21,
            size: 64,
            (4, 1),
            (8, 1),
            (12, 8),
            (16, 1),
            (24, 1),
            (28, 1),
            (32, 2),
            (36, 8),
            (40, 1),
            (44, 1),
            (48, 2),
            (52, 8));

        depth[20] = depth[21] = 255;

        if (!MatchesOrdinaryEntityMaskState(records: records))
        {
            throw new InvalidOperationException(message: "Verified EntityMask stream state refused.");
        }

        depth[56] = 1;

        if (MatchesOrdinaryEntityMaskState(records: records))
        {
            throw new InvalidOperationException(message: "EntityMask stream with depth bounds admitted.");
        }

        depth[56] = 0;
        blend[48] = 7;

        if (MatchesOrdinaryEntityMaskState(records: records))
        {
            throw new InvalidOperationException(message: "EntityMask stream with partial color writes admitted.");
        }

        Console.WriteLine(value: "[graphics-probe] Ordinary EntityMask pipeline state admission passed (CPU only).");
    }
}
