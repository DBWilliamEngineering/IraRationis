// SPDX-License-Identifier: GPL-3.0-or-later
// IRX: ordinary stream fallback for the verified cached EntityMask recipe.

using System.Buffers.Binary;
using IraRationis.Graphics.Drawing.Models;
using IraRationis.Graphics.Shaders.Models;
using IraRationis.Shaders.Raster;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static partial class ConsoleGraphicsDevice
{
    private static bool IsOrdinaryEntityMaskPipeline(nint root, List<PipelineShader> shaders,
        List<PipelineStateRecord> records, bool stream, bool complete, VertexInputElement[]? input)
    {
        // Do the inexpensive stage identity checks before inspecting any root or state.
        return stream && complete && input is null or { Length: 0 } && shaders.Count == 2 &&
               shaders.Any(static shader =>
                   shader.Stage == 1 && shader.Hash == EntityMaskClearDepthCompiler.VertexContainerHash) &&
               shaders.Any(static shader =>
                   shader.Stage == 2 && shader.Hash == EntityMaskClearDepthCompiler.PixelContainerHash) &&
               MatchesEntityMaskRoot(root) && MatchesOrdinaryEntityMaskState(records);
    }

    private static bool MatchesOrdinaryEntityMaskState(List<PipelineStateRecord> records)
    {
        if (records.Count != 8)
        {
            return false;
        }

        var blend = Find(8, 336);
        var mask = Find(9, 8);
        var raster = Find(10, 48);
        var topology = Find(14, 8);
        var targets = Find(15, 40);
        var depthFormat = Find(16, 8);
        var samples = Find(17, 16);
        var depth = Find(21, 64);

        if (blend == null || mask == null || raster == null || topology == null || targets == null ||
            depthFormat == null || samples == null || depth == null)
        {
            return false;
        }

        // The existing verified host shader writes all three attachments unconditionally.
        // Disabled blend factors and unused slots are irrelevant; enabled operations are not.
        if (EntityMaskStateWord(blend, 4) != 0 || EntityMaskStateWord(blend, 8) > 1)
        {
            return false;
        }

        for (var target = 0; target < (EntityMaskStateWord(blend, 8) == 0 ? 1 : 3); target++)
        {
            var at = 12 + target * 40;

            if (EntityMaskStateWord(blend, at) != 0 || EntityMaskStateWord(blend, at + 4) != 0 || blend[at + 36] != 15)
            {
                return false;
            }
        }

        if (EntityMaskStateWord(mask, 4) != uint.MaxValue || EntityMaskStateWord(topology, 4) != 3
                                                          || EntityMaskStateWord(samples, 4) != 1
                                                          || EntityMaskStateWord(samples, 8) != 0 ||
                                                          EntityMaskStateWord(targets, 4) != 28
                                                          || EntityMaskStateWord(targets, 8) != 49
                                                          || EntityMaskStateWord(targets, 12) != 28 ||
                                                          targets.AsSpan(16, 20).ContainsAnyExcept((byte)0)
                                                          || EntityMaskStateWord(targets, 36) != 3
                                                          || EntityMaskStateWord(depthFormat, 4) != 20)
        {
            return false;
        }

        // Solid, no cull, no depth bias, depth clipping, no multisample or conservative raster.
        // Winding does not affect this pass: both stencil faces have identical operations.
        if (EntityMaskStateWord(raster, 4) != 3 || EntityMaskStateWord(raster, 8) != 1
                                                || EntityMaskStateWord(raster, 12) > 1
                                                || EntityMaskStateWord(raster, 16) != 0 ||
                                                EntityMaskStateWord(raster, 20) != 0
                                                || EntityMaskStateWord(raster, 24) != 0
                                                || EntityMaskStateWord(raster, 28) != 1 ||
                                                EntityMaskStateWord(raster, 32) != 0
                                                || EntityMaskStateWord(raster, 36) != 0
                                                || EntityMaskStateWord(raster, 40) != 0
                                                || EntityMaskStateWord(raster, 44) != 0)
        {
            return false;
        }

        // Depth ALWAYS/write all, stencil KEEP/KEEP/ZERO/ALWAYS, both masks 0xff.
        // Do not admit depth bounds, different comparisons, or stencil suppression.
        return EntityMaskStateWord(depth, 4) == 1 && EntityMaskStateWord(depth, 8) == 1
                                                  && EntityMaskStateWord(depth, 12) == 8
                                                  && EntityMaskStateWord(depth, 16) == 1 &&
                                                  depth[20] == 255 && depth[21] == 255 && Face(24) && Face(40)
                                                  && EntityMaskStateWord(depth, 56) == 0;

        byte[]? Find(uint kind, int size)
        {
            byte[]? result = null;

            foreach (var record in records)
            {
                if (record.Kind != kind)
                {
                    continue;
                }

                if (result != null || record.Bytes.Length != size || EntityMaskStateWord(record.Bytes, 0) != kind)
                {
                    return null;
                }

                result = record.Bytes;
            }

            return result;
        }

        bool Face(int at)
        {
            return EntityMaskStateWord(depth!, at) == 1 && EntityMaskStateWord(depth!, at + 4) == 1
                                                        && EntityMaskStateWord(depth!, at + 8) == 2
                                                        && EntityMaskStateWord(depth!, at + 12) == 8;
        }
    }

    private static uint EntityMaskStateWord(ReadOnlySpan<byte> bytes, int offset)
    {
        return BinaryPrimitives.ReadUInt32LittleEndian(bytes[offset..]);
    }

    private static void VerifyOrdinaryEntityMaskState()
    {
        var records = new List<PipelineStateRecord>();

        byte[] Add(uint kind, int size, params (int Offset, uint Value)[] words)
        {
            var bytes = new byte[size];
            BinaryPrimitives.WriteUInt32LittleEndian(bytes, kind);

            foreach (var (offset, value) in words)
            {
                BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(offset), value);
            }

            records.Add(new PipelineStateRecord(kind, bytes));

            return bytes;
        }

        var blend = Add(8, 336);
        blend[48] = 15;
        Add(9, 8, (4, uint.MaxValue));
        Add(10, 48, (4, 3), (8, 1), (28, 1));
        Add(14, 8, (4, 3));
        Add(15, 40, (4, 28), (8, 49), (12, 28), (36, 3));
        Add(16, 8, (4, 20));
        Add(17, 16, (4, 1));
        var depth = Add(21, 64, (4, 1), (8, 1), (12, 8), (16, 1),
            (24, 1), (28, 1), (32, 2), (36, 8), (40, 1), (44, 1), (48, 2), (52, 8));
        depth[20] = depth[21] = 255;

        if (!MatchesOrdinaryEntityMaskState(records))
        {
            throw new InvalidOperationException("Verified EntityMask stream state refused.");
        }

        depth[56] = 1;

        if (MatchesOrdinaryEntityMaskState(records))
        {
            throw new InvalidOperationException("EntityMask stream with depth bounds admitted.");
        }

        depth[56] = 0;
        blend[48] = 7;

        if (MatchesOrdinaryEntityMaskState(records))
        {
            throw new InvalidOperationException("EntityMask stream with partial color writes admitted.");
        }

        Console.WriteLine("[graphics-probe] Ordinary EntityMask pipeline state admission passed (CPU only).");
    }
}
