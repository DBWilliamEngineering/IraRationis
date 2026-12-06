// /*
//  * @file PlanarColorPipeline.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Textures\PlanarColor\PlanarColorPipeline.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using System.Runtime.CompilerServices;
using IraRationis.Graphics.Commands;
using IraRationis.Graphics.Drawing;
using IraRationis.Graphics.Drawing.Models;
using IraRationis.Graphics.Resources;
using IraRationis.Graphics.Shaders.Models;
using IraRationis.Graphics.Textures;
using IraRationis.Graphics.Textures.Models;
using IraRationis.Shaders.Raster;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private static readonly ConditionalWeakTable<RecordedCommandState, Dictionary<nint, PlanarColorPipeline>>
        PlanarColorPipelines = new();

    private static readonly NativePipelineCache<GraphicsPipelineMetadata, PlanarColorPipeline>
        SharedPlanarColorPipelines = new(
            name: "planar-color",
            handles: static pipeline => (pipeline.Root, pipeline.Pipeline));

    private static bool IsPositionColorUvLayout(
        VertexInputElement[] elements)
    {
        return elements.Length == 3
            && elements.All(
                predicate: static element => element.Index == 0
                    && element.Slot == 0
                    && element.Class == 0
                    && element.Step == 0
                    && element.Name.ToUpperInvariant() switch
                    {
                        "POSITION" => element.Format == 6
                            && element.Offset == 0,
                        "COLOR" => element.Format == 28
                            && element.Offset == 12,
                        "TEXCOORD" => element.Format == 16
                            && element.Offset == 16,
                        var _ => false
                    })
            && elements
                .Select(
                    selector: static element =>
                        element.Name.ToUpperInvariant())
                .Distinct()
                .Count()
            == 3;
    }

    private static bool IsSrgbTextureStrip(
        GraphicsPipelineMetadata metadata)
    {
        return metadata.Shaders.Count == 2
            && metadata.Shaders.Any(
                predicate: static shader => shader.Stage == 1 && shader.Hash == SrgbTextureStripCompiler.VertexHash)
            && metadata.Shaders.Any(
                predicate: static shader =>
                    shader.Stage == 2 && shader.Hash == SrgbTextureStripCompiler.PixelHash);
    }

    private static PlanarColorPipeline? GetPlanarColorPipeline(
        RecordedCommandState state,
        GraphicsPipelineMetadata metadata,
        bool srgbTexture)
    {
        if (metadata.Root != state.Graphics.Signature
            || !IsRootSignature(value: metadata.Root)
            || !metadata.CompleteStream
            || !metadata.IsStream
            || metadata.Shaders.Count != 2
            || !TryNormalizeRectangleLayout(
                input: metadata.InputLayout,
                stride: 24,
                elements: out var elements)
            || !IsPositionColorUvLayout(elements: elements))
        {
            _ = RejectPlanarColorDraw(reason: "unsupported root signature, pipeline shape, or 24-byte input layout");

            return null;
        }

        var cache = PlanarColorPipelines.GetOrCreateValue(key: state);

        if (cache.TryGetValue(
                key: state.Pipeline,
                value: out var cached))
        {
            return cached;
        }

        var vertex = metadata.Shaders.FirstOrDefault(predicate: static shader => shader.Stage == 1);
        var pixel = metadata.Shaders.FirstOrDefault(predicate: static shader => shader.Stage == 2);

        if (vertex == null || pixel == null)
        {
            return null;
        }

        var hostMetadata = metadata;

        if (srgbTexture
            && !TextureStripDepthPolicy.TryNormalize(
                metadata: metadata,
                normalized: out hostMetadata))
        {
            _ = RejectPlanarColorDraw(reason: "sRGB texture-strip requires disabled depth, writes, stencil and bounds");

            return null;
        }

        if (SharedPlanarColorPipelines.Acquire(
                metadata: metadata,
                state: state) is { } shared)
        {
            cache.Add(
                key: state.Pipeline,
                value: shared);

            return shared;
        }

        void* root = null;
        nint pipeline = 0;

        try
        {
            var guestRoot = RootSignatureBlob(value: metadata.Root)
                .ToArray();

            var translated = srgbTexture
                ? SrgbTextureStripCompiler.Translate(
                    vertex: vertex.Container.Bytes,
                    pixel: pixel.Container.Bytes,
                    root: guestRoot)
                : PlanarColorShaderCompiler.Translate(
                    vertex: vertex.Container.Bytes,
                    pixel: pixel.Container.Bytes,
                    root: guestRoot);

            var report = Console.Error;

            var vertexShader = CompileHostShader(
                source: translated.VertexSource,
                profile: "vs_5_1",
                report: report);

            var pixelShader = CompileHostShader(
                source: translated.PixelSource,
                profile: "ps_5_1",
                report: report);

            var blob = SerializePlanarColorRoot(report: report);

            if (vertexShader == null || pixelShader == null || blob == null)
            {
                return null;
            }

            var rootId = RootSignatureId;

            fixed (byte* bytes = blob)
            {
                var resultCode = CreateWorkbenchRootSignature(
                    nodes: 0,
                    data: bytes,
                    size: (nuint)blob.Length,
                    iid: &rootId,
                    root: &root);

                if (resultCode < 0 || root == null)
                {
                    _ = RejectPlanarColorDraw(reason: $"host root creation HRESULT=0x{resultCode:X8}");

                    return null;
                }
            }

            pipeline = CreatePlanarColorPipeline(
                root: root,
                vertexShader: vertexShader,
                pixelShader: pixelShader,
                metadata: hostMetadata,
                elements: elements,
                report: report);

            if (pipeline == 0)
            {
                return null;
            }

            var result = new PlanarColorPipeline(
                Root: (nint)root,
                Pipeline: pipeline,
                SrgbTexture: srgbTexture);

            state.HostViews.Add(item: (nint)root);

            root = null;

            state.HostViews.Add(item: pipeline);

            pipeline = 0;

            cache.Add(
                key: state.Pipeline,
                value: result);

            SharedPlanarColorPipelines.Publish(
                metadata: metadata,
                value: result);

            return result;
        }
        catch (Exception exception) when (exception is InvalidDataException
                                              or ArgumentException
                                              or NotSupportedException
                                              or OverflowException
                                              or DllNotFoundException
                                              or EntryPointNotFoundException)
        {
            _ = RejectPlanarColorDraw(reason: exception.Message);

            return null;
        }
        finally
        {
            if (pipeline != 0)
            {
                _ = HostRelease(value: pipeline);
            }

            if (root != null)
            {
                _ = HostRelease(value: (nint)root);
            }
        }
    }

    private static nint CreatePlanarColorPipeline(
        void* root,
        byte[] vertexShader,
        byte[] pixelShader,
        GraphicsPipelineMetadata metadata,
        VertexInputElement[] elements,
        TextWriter report,
        uint colorFormat = HostTextureViewFormats.Rgba8Unorm)
    {
        var native = stackalloc NativeVertexInputElement[3];

        fixed (byte* position = "POSITION\0"u8)
        {
            fixed (byte* color = "COLOR\0"u8)
            {
                fixed (byte* textureCoordinate = "TEXCOORD\0"u8)
                {
                    for (var elementIndex = 0; elementIndex < elements.Length; elementIndex++)
                    {
                        var element = elements[elementIndex];

                        native[elementIndex] = new NativeVertexInputElement
                        {
                            Name = element.Name.ToUpperInvariant() switch
                            {
                                "POSITION" => (nint)position,
                                "COLOR" => (nint)color,
                                var _ => (nint)textureCoordinate
                            },
                            Index = element.Index,
                            Format = element.Format,
                            Slot = element.Slot,
                            Offset = element.Offset,
                            Class = element.Class,
                            Step = element.Step
                        };
                    }

                    return CreatePipelineCandidate(
                        root: root,
                        vertexShader: vertexShader,
                        pixelShader: pixelShader,
                        pipeline: metadata,
                        report: report,
                        geometryShader: null,
                        inputElements: native,
                        inputCount: (uint)elements.Length,
                        allowDepthless: true,
                        colorFormat: colorFormat);
                }
            }
        }
    }
}
