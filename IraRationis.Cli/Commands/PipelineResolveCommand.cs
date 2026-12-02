/*
 * @file PipelineResolveCommand.cs
 * @description Matches local pipeline capture stages against their shader archive containers.
 * @author Damon William
 * @date 2026-11-28
 */

using IraRationis.Game.Archives;
using IraRationis.Game.Archives.Models;
using IraRationis.Graphics.Shaders;
using IraRationis.Graphics.Shaders.Models;
using IraRationis.Shaders.Native.Models;
using IraRationis.Shaders.Raster;

namespace IraRationis.Cli.Commands;

internal static class PipelineResolveCommand
{
    private const int MaximumCaptureDirectories = 64;
    private const int MaximumOutputMetadataBytes = 64 * 1024;
    private const int CachedGraphicsSlots = 7;
    private const int CachedComputeSlots = 1;

    internal static int Execute(string archivePath, string captureDirectory, TextWriter writer)
    {
        var directories = Directory.EnumerateDirectories(captureDirectory)
            .Take(MaximumCaptureDirectories + 1).Order(StringComparer.Ordinal).ToArray();

        if (directories.Length > MaximumCaptureDirectories)
        {
            throw new InvalidDataException("Pipeline capture directory exceeds its sample budget.");
        }

        var requests =
            new List<(string Directory, string Capture, int Slot, NativeShaderStage Stage, ShaderProgramIdentity
                Identity)>();
        var requested = new HashSet<ShaderProgramIdentity>();
        var unsupported = 0;

        foreach (var directory in directories)
        {
            var name = Path.GetFileName(directory);
            var graphics = name.StartsWith("graphics-", StringComparison.Ordinal);

            if (!graphics && !name.StartsWith("compute-", StringComparison.Ordinal))
            {
                continue;
            }

            if (graphics)
            {
                WriteGraphicsOutputs(directory, name, writer);
            }
            else
            {
                WriteComputeDispatch(directory, name, writer);
            }

            var slotCount = graphics ? CachedGraphicsSlots : CachedComputeSlots;

            for (var slot = 0; slot < slotCount; slot++)
            {
                var path = Path.Combine(directory, $"{slot}-code.bin");

                if (!File.Exists(path))
                {
                    continue;
                }

                if (StageForSlot(graphics, slot) is not { } stage)
                {
                    writer.WriteLine($"capture={name} slot={slot} status=UnsupportedStage");
                    unsupported++;

                    continue;
                }

                if (!TryReadCodeIdentity(path, out var identity))
                {
                    writer.WriteLine($"capture={name} slot={slot} status=TruncatedCodeIdentity");
                    unsupported++;

                    continue;
                }

                requests.Add((directory, name, slot, stage, identity));
                requested.Add(identity);
            }
        }

        if (requests.Count == 0)
        {
            throw new InvalidDataException("No recognizable cached shader code was found in the capture directory.");
        }

        var archive = ReadBoundedFile(archivePath, ShaderArchiveIndex.MaximumArchiveBytes);
        var index = ShaderArchiveIndex.Build(archive, requested);
        var resolved = 0;

        foreach (var request in requests)
        {
            var outcome = index.Resolve(request.Identity, request.Stage, out var match);
            writer.Write(
                $"capture={request.Capture} slot={request.Slot} stage={request.Stage} identity={request.Identity} status={outcome}");

            if (match is not null)
            {
                writer.Write(
                    $" archiveOffset=0x{match.ArchiveOffset:X} programIndex={match.ProgramIndex} containerBytes={match.Container.Length}"
                    +
                    $" containerSha256={match.ContainerSha256} nativeSha256={match.ProgramSha256} name={match.Name ?? "<unnamed>"}");

                if (match.Stage == NativeShaderStage.Pixel
                    && match.ContainerSha256 == DepthDownsampleCompiler.ContainerHash &&
                    DepthDownsampleCompiler.TryTranslate(match.Container, out _))
                {
                    var code = ReadCaptureMetadata(request.Directory, request.Capture, $"{request.Slot}-code.bin",
                        "cachedCode", TextWriter.Null);
                    var bindings = ReadCaptureMetadata(request.Directory, request.Capture,
                        $"{request.Slot}-metadata.bin",
                        "cachedBindings", TextWriter.Null);
                    var cachedProgramVerified = DepthDownsampleCompiler.HasVerifiedCachedProgram(code, bindings);

                    writer.Write(
                        $" lowering=VerifiedDepthDownsampleMaxPixel cachedProgramVerified={cachedProgramVerified}");
                }

                resolved++;
            }

            writer.WriteLine();
        }

        var unresolved = requests.Count - resolved;
        writer.WriteLine(
            $"Pipeline archive stages resolved={resolved} unresolved={unresolved} unsupported={unsupported}.");

        return unresolved == 0 && unsupported == 0 ? 0 : 1;
    }

    private static void WriteGraphicsOutputs(string directory, string capture, TextWriter writer)
    {
        var metadata = ReadCaptureMetadata(directory, capture, "outputs.bin", "outputMetadata", writer);

        if (metadata is null)
        {
            return;
        }

        if (!CachedGraphicsOutputReader.TryRead(metadata, out var layout) || layout is null)
        {
            writer.WriteLine($"capture={capture} outputMetadata=MalformedOrUnsupported");

            return;
        }

        writer.WriteLine($"capture={capture} rtvs=[{string.Join(",", layout.RenderTargetFormats.ToArray())}] " +
                         $"dsv={layout.DepthFormat} topology={layout.Topology} modifiers=0x{layout.TopologyModifiers:X} "
                         +
                         $"samples={layout.SampleCount} vertexInputs={layout.VertexInputCount}");
    }

    private static void WriteComputeDispatch(string directory, string capture, TextWriter writer)
    {
        var metadata = ReadCaptureMetadata(directory, capture, "state.bin", "dispatchMetadata", writer);

        if (metadata is null)
        {
            return;
        }

        if (!CachedComputeDispatchLayout.TryRead(metadata, out var dispatch))
        {
            writer.WriteLine($"capture={capture} dispatchMetadata=MalformedOrUnsupported");

            return;
        }

        writer.WriteLine(
            $"capture={capture} threads={dispatch.ThreadsX}x{dispatch.ThreadsY}x{dispatch.ThreadsZ} wave32={dispatch.Wave32}");
    }

    private static byte[]? ReadCaptureMetadata(string directory, string capture, string filename, string field,
        TextWriter writer)
    {
        var path = Path.Combine(directory, filename);

        if (!File.Exists(path))
        {
            writer.WriteLine($"capture={capture} {field}=Missing");

            return null;
        }

        if (new FileInfo(path).Length > MaximumOutputMetadataBytes)
        {
            writer.WriteLine($"capture={capture} {field}=OverBudget");

            return null;
        }

        return ReadBoundedFile(path, MaximumOutputMetadataBytes);
    }

    private static NativeShaderStage? StageForSlot(bool graphics, int slot)
    {
        return (graphics, slot) switch
        {
            (false, 0) => NativeShaderStage.Compute,
            (true, 0) => NativeShaderStage.Pixel,
            (true, 1) => NativeShaderStage.Vertex,
            (true, 2) => NativeShaderStage.Mesh,
            _ => null
        };
    }

    private static bool TryReadCodeIdentity(string path, out ShaderProgramIdentity identity)
    {
        identity = default;

        using var stream = File.OpenRead(path);

        if (stream.Length < ShaderProgramIdentity.ByteCount)
        {
            return false;
        }

        Span<byte> prefix = stackalloc byte[ShaderProgramIdentity.ByteCount];
        stream.ReadExactly(prefix);

        return ShaderProgramIdentity.TryRead(prefix, out identity);
    }

    private static byte[] ReadBoundedFile(string path, int maximumBytes)
    {
        using var stream = File.OpenRead(path);
        var length = stream.Length;

        if (length > maximumBytes)
        {
            throw new InvalidDataException($"File exceeds the {maximumBytes}-byte input budget: {path}");
        }

        var data = GC.AllocateUninitializedArray<byte>((int)length);
        stream.ReadExactly(data);

        return data;
    }
}
