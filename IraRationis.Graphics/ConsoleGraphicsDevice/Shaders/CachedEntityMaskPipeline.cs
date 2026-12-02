/*
 * @file CachedEntityMaskPipeline.cs
 * @description Admits the captured EntityMask clear and depth-copy pipeline from verified console cache bytes.
 * @author Damon William
 * @date 2026-11-29
 */

using IraRationis.Graphics.Shaders;
using IraRationis.Graphics.Shaders.Models;
using IraRationis.Shaders.Raster;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private const int EntityMaskVertexArchiveMarker = 0x1A20F4;
    private const int EntityMaskPixelArchiveMarker = 0x5159D56;
    private const int EntityMaskRootBytes = 1676;
    private const int EntityMaskStateBytes = 388;
    private const int EntityMaskOutputBytes = 80;
    private const int EntityMaskPixelCodeBytes = 384;
    private const int EntityMaskPixelBindingBytes = 144;
    private const int EntityMaskVertexCodeBytes = 320;
    private const int EntityMaskVertexBindingBytes = 496;
    private const int EntityMaskVertexCodeRange = CachedPipelineDescriptorReader.ShaderRangeStart +
                                                  CachedPipelineDescriptorReader.ShaderRangeStride;
    private const string EntityMaskRootHash = "52B3BC96266EBEF5AE3B21D8830C94CA91404D236A096FF7298A1B4A741CDD15";
    private const string EntityMaskStateHash = "CB158B2F01A838DD2F1AF038BA65BB0C0BED475361B0F05C7A4FA193E5625FCC";
    private const string EntityMaskOutputHash = "ED00823DAE42D25561866119D8EE6803FCC94E2C2ADE4E0D719B3BA6946D0B85";
    private const string EntityMaskPixelCodeHash = "A8AE4444926627E5C356C4BE15F4665A874F5EB2AA2E03742043DAF1A3BF968D";
    private const string EntityMaskPixelBindingHash =
        "F102E2C989E079AAC075692F8C95DD7FF4E0ED38C8903147518C4F38BF3B17D3";
    private const string EntityMaskVertexCodeHash = "3C82D30147ADFB5A97C7C99E23C960E2C111DB48AF1E63BC7D515C86AAB46913";
    private const string EntityMaskVertexBindingHash =
        "2D0878C96B9D2FE9F2E2B77AB88137D3D3D0EB8459B53716DD8C58160B127CF2";

    private static EntityMaskShaderPair? _cachedEntityMaskShaders;

    public static bool ConfigureEntityMaskClearDepth(Func<int, byte[]?> readArchiveContainer)
    {
        ArgumentNullException.ThrowIfNull(readArchiveContainer);
        var vertex = readArchiveContainer(EntityMaskVertexArchiveMarker);
        var pixel = readArchiveContainer(EntityMaskPixelArchiveMarker);
        var shaders = vertex is not null && pixel is not null &&
                      EntityMaskClearDepthCompiler.TryTranslate(vertex, pixel, out _, out _)
            ? new EntityMaskShaderPair(vertex.ToArray(), pixel.ToArray())
            : null;

        Volatile.Write(ref _cachedEntityMaskShaders, shaders);

        return shaders is not null;
    }

    private static bool TryCreateCachedEntityMaskPipeline(nint address, Guid* iid, nint* output, out int result)
    {
        result = NotImplemented;
        var shaders = Volatile.Read(ref _cachedEntityMaskShaders);

        if (shaders is null || address == 0)
        {
            return false;
        }

        const bool graphics = true;
        Span<byte> descriptor = stackalloc byte[CachedPipelineDescriptorReader.DescriptorBytes(graphics)];
        Span<CachedPipelineRange> ranges =
            stackalloc CachedPipelineRange[CachedPipelineDescriptorReader.MaximumRangeCount];

        if (!TryReadGuestMemory((ulong)address, descriptor) ||
            !CachedPipelineDescriptorReader.TryDecode(descriptor, graphics, ranges, out var root) ||
            !MatchesEntityMaskCache(ranges) || !MatchesEntityMaskRoot((nint)root))
        {
            return false;
        }

        if (output != null)
        {
            *output = 0;
        }

        fixed (byte* vertex = shaders.Vertex)
        fixed (byte* pixel = shaders.Pixel)
        {
            ReadOnlySpan<ShaderBytecode> stages =
            [
                new() { Code = vertex, Size = (nuint)shaders.Vertex.Length },
                new() { Code = pixel, Size = (nuint)shaders.Pixel.Length }
            ];
            ReadOnlySpan<uint> kinds = [1, 2];
            result = StoreGraphicsPipeline((nint)root, stages, kinds, [], true, true, iid, output,
                entityMaskClearDepth: true);
        }

        if (result == 0)
        {
            TraceGraphicsSuccess("[graphics] Cached EntityMask clear and depth-copy pipeline admitted.");
        }

        return true;
    }

    private static bool MatchesEntityMaskRoot(nint root)
    {
        if (!IsRootSignature(root))
        {
            return false;
        }

        var rootBlob = RootSignatureBlob(root);

        return rootBlob.Length == EntityMaskRootBytes && HasCachedPayloadHash(rootBlob, EntityMaskRootHash);
    }

    private static bool MatchesEntityMaskCache(ReadOnlySpan<CachedPipelineRange> ranges)
    {
        var pixel = CachedPipelineDescriptorReader.ShaderRangeStart;
        var vertex = EntityMaskVertexCodeRange;
        var state = ranges[CachedPipelineDescriptorReader.StateRangeIndex];
        var outputs = ranges[CachedPipelineDescriptorReader.OutputRangeIndex];

        if (state.ByteCount != EntityMaskStateBytes || outputs.ByteCount != EntityMaskOutputBytes ||
            ranges[pixel].ByteCount != EntityMaskPixelCodeBytes
            || ranges[pixel + 1].ByteCount != EntityMaskPixelBindingBytes ||
            ranges[vertex].ByteCount != EntityMaskVertexCodeBytes
            || ranges[vertex + 1].ByteCount != EntityMaskVertexBindingBytes)
        {
            return false;
        }

        foreach (var remaining in ranges[(vertex + CachedPipelineDescriptorReader.ShaderRangeStride)..])
        {
            if (remaining.ByteCount != 0)
            {
                return false;
            }
        }

        Span<byte> snapshot = stackalloc byte[EntityMaskVertexBindingBytes];

        return MatchesCachedRange(ranges[pixel], EntityMaskPixelCodeHash, snapshot) &&
               MatchesCachedRange(ranges[vertex], EntityMaskVertexCodeHash, snapshot) &&
               MatchesCachedRange(state, EntityMaskStateHash, snapshot) &&
               MatchesCachedRange(outputs, EntityMaskOutputHash, snapshot) &&
               MatchesCachedRange(ranges[pixel + 1], EntityMaskPixelBindingHash, snapshot) &&
               MatchesCachedRange(ranges[vertex + 1], EntityMaskVertexBindingHash, snapshot);
    }
}
