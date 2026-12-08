using System.Buffers.Binary;
using IraRationis.Graphics.Drawing;
using IraRationis.Graphics.Drawing.Models;
using IraRationis.Graphics.Shaders.Models;
using IraRationis.Shaders.VertexFetch;
using IraRationis.Shaders.VertexFetch.Models;
using TerraFX.Interop.DirectX;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    public static bool IsGuestRasterVertexCandidate(byte[] vertex)
    {
        return Rdna2VertexFetchCompiler.IsVertexStageCandidate(vertex);
    }

    public static bool IsGuestRasterPixelCandidate(byte[] pixel)
    {
        return Rdna2VertexFetchCompiler.TryPreparePixelStage(pixel) is not null;
    }

    // Only the existing live vertex-fetch draw ABI is admitted. A captured PSO
    // cannot prove the dynamic resource bindings or that a draw ever executes.
    public static string PrepareGuestRasterPipeline(GuestPipelineDefinition definition,
        byte[] vertex, byte[] pixel, byte[] guestRoot, TextWriter report)
    {
        if (!TryGetCapturedVertexFetchState(definition, out var hostState, out var colorFormat,
            out var depthBound, out var depthBoundsEnabled) || hostState is null)
        {
            return "state-refused";
        }
        try
        {
            var pair = Rdna2VertexFetchCompiler.Translate(vertex, pixel, guestRoot);
            if ((_host == null && InitializeHost() < 0) || _host == null)
            {
                return "host-unavailable";
            }
            lock (HostResourceGate)
            {
                var pipeline = MaterializeVertexFetchPipeline(pair, hostState, colorFormat, depthBound,
                    depthBoundsEnabled, report, requirePersistence: true);
                if (pipeline is null)
                {
                    return "driver-or-compiler-refused";
                }
                ReleaseHostObject(pipeline.Pipeline);
                ReleaseHostObject(pipeline.Root);
                return "native-ready";
            }
        }
        catch (Exception exception) when (exception is InvalidDataException or IOException
            or UnauthorizedAccessException or ArgumentException or NotSupportedException
            or OverflowException or InvalidOperationException or DllNotFoundException or EntryPointNotFoundException)
        {
            report.WriteLine($"[guest-raster-materialize] refused: {exception.Message}");
            return "translation-or-binding-refused";
        }
    }

    private static bool TryGetCapturedVertexFetchState(GuestPipelineDefinition definition,
        out GraphicsPipelineMetadata? hostState, out uint colorFormat, out bool depthBound,
        out bool depthBoundsEnabled)
    {
        hostState = null;
        colorFormat = 0;
        depthBound = false;
        depthBoundsEnabled = false;
        if (definition.Compute || !definition.Stream || !definition.Complete || definition.Extensions != 0
            || definition.Stages.Length != 2 || definition.Input.Length != 0 || definition.State.Length != 8)
        {
            return false;
        }
        var stageMask = 0u;
        foreach (var stage in definition.Stages)
        {
            if (stage.Stage is not (1 or 2) || (stageMask & (1u << (int)stage.Stage)) != 0)
            {
                return false;
            }
            stageMask |= 1u << (int)stage.Stage;
        }
        var records = new List<PipelineStateRecord>(8);
        var seen = 0u;
        foreach (var record in definition.State)
        {
            if (record.Kind is not (8 or 9 or 10 or 14 or 15 or 16 or 17 or 21)
                || (seen & (1u << (int)record.Kind)) != 0)
            {
                return false;
            }
            var payload = ShaderPipelinePayloadSize(record.Kind);
            if (record.Bytes.Length != ((payload + 4 + 7) & ~7)
                || BinaryPrimitives.ReadUInt32LittleEndian(record.Bytes) != record.Kind)
            {
                return false;
            }
            seen |= 1u << (int)record.Kind;
            if (record.Kind == 16)
            {
                depthBound = BinaryPrimitives.ReadUInt32LittleEndian(record.Bytes.AsSpan(4)) != 0;
            }
            records.Add(new PipelineStateRecord(record.Kind, record.Bytes));
        }
        var guest = new GraphicsPipelineMetadata(0, [], records, true, true);
        if (!TryPrepareVertexFetchHostState(guest, depthBound, out var normalized, out colorFormat))
        {
            return false;
        }
        foreach (var record in normalized.State)
        {
            if (!IsPipelineStateCompatible(record, rectangle: false, allowDepthless: !depthBound,
                colorFormat: colorFormat, vertexFetch: true))
            {
                return false;
            }
            if (record.Kind == 21)
            {
                depthBoundsEnabled = BinaryPrimitives.ReadUInt32LittleEndian(record.Bytes.AsSpan(56)) != 0;
            }
        }
        hostState = normalized;
        return true;
    }

    // Returns two owned COM references. Both the offline materializer and the live
    // draw acquisition use exactly this root reconstruction, bytecode and PSO recipe.
    private static VertexFetchPipeline? MaterializeVertexFetchPipeline(VertexFetchShaderPair pair,
        GraphicsPipelineMetadata hostState, uint colorFormat, bool depthBound, bool depthBoundsEnabled,
        TextWriter report, bool requirePersistence)
    {
        if (_host == null || !VertexFetchColorPolicy.Supports(colorFormat, depthBound)
            || !SupportsHostTextureAccess(colorFormat, D3D12_FORMAT_SUPPORT1.D3D12_FORMAT_SUPPORT1_RENDER_TARGET))
        {
            report.WriteLine($"[guest-raster-materialize] Host RTV format refused: {colorFormat}.");
            return null;
        }
        var vertex = requirePersistence
            ? CompilePersistentShader(pair.VertexSource, "vs_5_1", report, requirePersistence: true)
            : CompileHostShader(pair.VertexSource, "vs_5_1", report);
        var pixel = requirePersistence
            ? CompilePersistentShader(pair.PixelSource, "ps_5_1", report, requirePersistence: true)
            : CompileHostShader(pair.PixelSource, "ps_5_1", report);
        if (vertex is null || pixel is null)
        {
            return null;
        }
        var rootBlob = SerializeHostRoot(pair, report);
        if (rootBlob is null)
        {
            return null;
        }
        void* root = null;
        nint pipeline = 0;
        try
        {
            var iid = RootSignatureId;
            fixed (byte* bytes = rootBlob)
            {
                if (CreateWorkbenchRootSignature(0, bytes, (nuint)rootBlob.Length, &iid, &root) < 0
                    || root == null)
                {
                    return null;
                }
            }
            pipeline = CreatePipelineCandidate(root, vertex, pixel, hostState, report,
                allowDepthless: !depthBound, colorFormat: colorFormat, vertexFetch: true);
            if (pipeline == 0)
            {
                return null;
            }
            var result = new VertexFetchPipeline(pair, (nint)root, pipeline, colorFormat, depthBound,
                DepthTargetPolicy.PotentialWritePlanes(hostState), depthBoundsEnabled);
            root = null;
            pipeline = 0;
            return result;
        }
        finally
        {
            ReleaseHostObject(pipeline);
            ReleaseHostObject((nint)root);
        }
    }
}
