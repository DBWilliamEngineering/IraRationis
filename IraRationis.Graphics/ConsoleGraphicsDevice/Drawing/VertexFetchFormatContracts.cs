using System.Buffers.Binary;
using IraRationis.Graphics.Drawing;
using IraRationis.Graphics.Resources;
using IraRationis.Graphics.Shaders.Models;
using IraRationis.Shaders.VertexFetch.Models;
using TerraFX.Interop.DirectX;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private static void VerifyVertexFetchColorFormats(VertexFetchShaderPair pair, TextWriter report)
    {
        ReadOnlySpan<uint> formats = [VertexFetchColorPolicy.Rgb10A2, HostTextureViewFormats.Rgb11Float,
            HostTextureViewFormats.Rgba8Srgb, VertexFetchColorPolicy.Bgra8, VertexFetchColorPolicy.Bgra8Srgb];
        var tested = 0;
        foreach (var format in formats)
        {
            foreach (var depth in new[] { false, true })
            {
                var guest = CreateAlphaVertexFetchProbeState(format, depth);
                var digest = new string('A', 64);
                var definition = new GuestPipelineDefinition(false, true, true, 0, digest,
                    [new GuestStageReference(1, digest), new GuestStageReference(2, digest)],
                    guest.State.Select(static record => new GuestFixedState(record.Kind, record.Bytes)).ToArray(), []);
                if (!TryGetCapturedVertexFetchState(definition, out var hostState, out var admittedFormat,
                    out var depthBound, out var bounds) || hostState is null || depthBound != depth
                    || admittedFormat != format || bounds || DepthTargetPolicy.PotentialWritePlanes(hostState) != (depth ? 1u : 0u))
                {
                    throw new InvalidOperationException($"Vertex-fetch state refused format {format}, depth={depth}.");
                }
                var targetIndex = Array.FindIndex(definition.State, static record => record.Kind == 15);
                var targets = (byte[])definition.State[targetIndex].Bytes.Clone();
                BinaryPrimitives.WriteUInt32LittleEndian(targets.AsSpan(8), format);
                var bad = (GuestFixedState[])definition.State.Clone();
                bad[targetIndex] = new GuestFixedState(15, targets);
                if (TryGetCapturedVertexFetchState(definition with { State = bad }, out _, out _, out _, out _))
                {
                    throw new InvalidOperationException("Unbound extra render target was admitted.");
                }
                if (!SupportsHostTextureAccess(format, D3D12_FORMAT_SUPPORT1.D3D12_FORMAT_SUPPORT1_RENDER_TARGET))
                {
                    report.WriteLine($"[graphics-probe] Vertex-fetch format {format} not supported by host; draw not executed.");
                    continue;
                }
                var native = MaterializeVertexFetchPipeline(pair, hostState, format, depth, bounds, report,
                    requirePersistence: false) ?? throw new InvalidOperationException($"Vertex-fetch PSO creation failed for {format}.");
                try
                {
                    ExecuteTranslatedDraw(pair, native.Root, native.Pipeline, format, depth, report);
                    tested++;
                }
                finally
                {
                    ReleaseHostObject(native.Pipeline);
                    ReleaseHostObject(native.Root);
                }
            }
        }
        VerifyVertexFetchDepthStencilWrites();
        report.WriteLine($"[graphics-probe] Expanded vertex-fetch RTV states, GPU format readbacks and depth/stencil write sets: draws={tested} (authored inputs).");
    }

    private static void VerifyVertexFetchDepthStencilWrites()
    {
        var source = CreateAlphaVertexFetchProbeState(HostTextureViewFormats.Rgba8Unorm, true);
        var records = source.State.ToList();
        var index = records.FindIndex(static record => record.Kind == 21);
        var bytes = (byte[])records[index].Bytes.Clone();
        records[index] = new PipelineStateRecord(21, bytes);
        var metadata = source with { State = records };
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4), 0);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(8), 0);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(16), 1);
        bytes[21] = 255;
        ReadOnlySpan<int> operations = [24, 28, 32, 40, 44, 48];
        foreach (var offset in operations)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(offset), 1);
        }
        if (DepthTargetPolicy.PotentialWritePlanes(metadata) != 0)
        {
            throw new InvalidOperationException("KEEP-only stencil falsely classified as a writer.");
        }
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(32), 3);
        if (DepthTargetPolicy.PotentialWritePlanes(metadata) != 2)
        {
            throw new InvalidOperationException("Stencil-only write was not identified.");
        }
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(8), 1);
        if (DepthTargetPolicy.PotentialWritePlanes(metadata) != 3)
        {
            throw new InvalidOperationException("Combined depth and stencil writes were not identified.");
        }
        bytes[21] = 0;
        if (DepthTargetPolicy.PotentialWritePlanes(metadata) != 1)
        {
            throw new InvalidOperationException("Zero stencil write mask incorrectly marked a writer.");
        }
    }
}
