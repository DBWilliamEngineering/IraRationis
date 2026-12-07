using IraRationis.Shaders.Compute;
using IraRationis.Shaders.Containers;
using IraRationis.Shaders.Native;
using IraRationis.Shaders.Native.Models;
using IraRationis.Shaders.Raster;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static partial class ConsoleGraphicsDevice
{
    // The same existing production sources used by their runtime routes. This
    // prepares bytecode, not a proof of root binding or full stage equivalence.
    // Never route an arbitrary container by a similar instruction or signature.
    private static (string Profile, string Source)? FindExistingCorpusStage(
        string identity)
    {
        return identity switch
        {
            IndexedUiCompiler.VertexHash or IndexedUiCompiler.PlainVertexHash => ("vs_5_1",
                IndexedUiCompiler.VertexSource),
            IndexedUiCompiler.PixelHash => ("ps_5_1", IndexedUiCompiler.PixelSource),
            IndexedUiCompiler.PlainPixelHash => ("ps_5_1", IndexedUiCompiler.PlainPixelSource),
            IndexedUiCompiler.AlphaVertexHash => ("vs_5_1", IndexedUiCompiler.AlphaVertexSource),
            IndexedUiCompiler.AlphaPixelHash => ("ps_5_1", IndexedUiCompiler.AlphaPixelSource),
            IndexedUiCompiler.DualAlphaVertexHash => ("vs_5_1", IndexedUiCompiler.DualAlphaVertexSource),
            IndexedUiCompiler.DualAlphaPixelHash => ("ps_5_1", IndexedUiCompiler.DualAlphaPixelSource),
            IndexedUiCompiler.BatchedMaskVertexHash => ("vs_5_1", IndexedUiCompiler.BatchedMaskVertexSource),
            IndexedUiCompiler.BatchedMaskPixelHash => ("ps_5_1", IndexedUiCompiler.BatchedMaskPixelSource),
            IndexedUiCompiler.TransformedTextureVertexHash => ("vs_5_1",
                IndexedUiCompiler.TransformedTextureVertexSource),
            IndexedUiCompiler.TransformedTexturePixelHash =>
                ("ps_5_1", IndexedUiCompiler.TransformedTexturePixelSource),
            IndexedUiCompiler.BatchedDualTextureVertexHash => ("vs_5_1",
                IndexedUiCompiler.BatchedDualTextureVertexSource),
            IndexedUiCompiler.BatchedDualTexturePixelHash =>
                ("ps_5_1", IndexedUiCompiler.BatchedDualTexturePixelSource),
            EntityMaskClearDepthCompiler.VertexContainerHash => ("vs_5_1", EntityMaskClearDepthCompiler.VertexSource),
            EntityMaskClearDepthCompiler.PixelContainerHash => ("ps_5_1", EntityMaskClearDepthCompiler.PixelSource),
            DecorationAtlasCompiler.VertexHash => ("vs_5_1", DecorationAtlasCompiler.VertexSource),
            DecorationAtlasCompiler.PixelHash => ("ps_5_1", DecorationAtlasCompiler.PixelSource),
            DecorationBlendCompiler.PixelHash => ("ps_5_1", DecorationBlendCompiler.PixelSource),
            DecorationNormalCompiler.PixelHash => ("ps_5_1", DecorationNormalCompiler.PixelSource),
            WaveMipReductionCompiler.ContainerHash => ("cs_5_1", WaveMipReductionCompiler.GetHostSource(levels: 4)),
            WaveMipReductionCompiler.ThreeLevelContainerHash => ("cs_5_1",
                WaveMipReductionCompiler.GetHostSource(levels: 3)),
            var _ => null
        };
    }

    private static bool HasSingleCorpusStage(
        byte[] bytes,
        string profile)
    {
        var stage = profile switch
        {
            "vs_5_1" => NativeShaderStage.Vertex,
            "ps_5_1" => NativeShaderStage.Pixel,
            "cs_5_1" => NativeShaderStage.Compute,
            var _ => throw new ArgumentException(
                message: "Unsupported corpus stage profile.",
                paramName: nameof(profile))
        };

        var programs = NativeProgramReader.Read(container: ShaderContainer.Parse(memory: bytes));

        return programs.Count == 1 && programs[index: 0].Stage == stage;
    }

    private static string PrepareExistingCorpusStage(
        byte[] bytes,
        string profile,
        string source,
        TextWriter report)
    {
        if (!HasSingleCorpusStage(
                bytes: bytes,
                profile: profile))
        {
            return "binding-or-native-refused";
        }

        return CompilePersistentShader(
            source: source,
            profile: profile,
            report: report,
            requirePersistence: true) is not null
            ? "bytecode-ready"
            : "compile-or-persistence-refused";
    }
}
