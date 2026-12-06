// /*
//  * @file PipelineResolveCommand.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Cli\Commands\PipelineResolveCommand.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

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

    internal static int Execute(
        string archivePath,
        string captureDirectory,
        TextWriter writer)
    {
        var directories = Directory
            .EnumerateDirectories(path: captureDirectory)
            .Take(count: MaximumCaptureDirectories + 1)
            .Order(comparer: StringComparer.Ordinal)
            .ToArray();

        if (directories.Length > MaximumCaptureDirectories)
        {
            throw new InvalidDataException(message: "Pipeline capture directory exceeds its sample budget.");
        }

        var requests =
            new List<(string Directory, string Capture, int Slot, NativeShaderStage Stage, ShaderProgramIdentity
                Identity)>();

        var requested = new HashSet<ShaderProgramIdentity>();
        var unsupported = 0;

        foreach (var directory in directories)
        {
            var name = Path.GetFileName(path: directory);

            var graphics = name.StartsWith(
                value: "graphics-",
                comparisonType: StringComparison.Ordinal);

            if (!graphics
                && !name.StartsWith(
                    value: "compute-",
                    comparisonType: StringComparison.Ordinal))
            {
                continue;
            }

            if (graphics)
            {
                WriteGraphicsOutputs(
                    directory: directory,
                    capture: name,
                    writer: writer);
            }
            else
            {
                WriteComputeDispatch(
                    directory: directory,
                    capture: name,
                    writer: writer);
            }

            var slotCount = graphics
                ? CachedGraphicsSlots
                : CachedComputeSlots;

            for (var slot = 0; slot < slotCount; slot++)
            {
                var path = Path.Combine(
                    path1: directory,
                    path2: $"{slot}-code.bin");

                if (!File.Exists(path: path))
                {
                    continue;
                }

                if (StageForSlot(
                        graphics: graphics,
                        slot: slot) is not { } stage)
                {
                    writer.WriteLine(value: $"capture={name} slot={slot} status=UnsupportedStage");
                    unsupported++;

                    continue;
                }

                if (!TryReadCodeIdentity(
                        path: path,
                        identity: out var identity))
                {
                    writer.WriteLine(value: $"capture={name} slot={slot} status=TruncatedCodeIdentity");
                    unsupported++;

                    continue;
                }

                requests.Add(item: (directory, name, slot, stage, identity));
                requested.Add(item: identity);
            }
        }

        if (requests.Count == 0)
        {
            throw new InvalidDataException(
                message: "No recognizable cached shader code was found in the capture directory.");
        }

        var archive = ReadBoundedFile(
            path: archivePath,
            maximumBytes: ShaderArchiveIndex.MaximumArchiveBytes);

        var index = ShaderArchiveIndex.Build(
            archive: archive,
            requested: requested);

        var resolved = 0;

        foreach (var request in requests)
        {
            var outcome = index.Resolve(
                identity: request.Identity,
                stage: request.Stage,
                match: out var match);

            writer.Write(
                value:
                $"capture={request.Capture} slot={request.Slot} stage={request.Stage} identity={request.Identity} status={outcome}");

            if (match is not null)
            {
                writer.Write(
                    value:
                    $" archiveOffset=0x{match.ArchiveOffset:X} programIndex={match.ProgramIndex} containerBytes={match.Container.Length}"
                    + $" containerSha256={match.ContainerSha256} nativeSha256={match.ProgramSha256} name={match.Name ?? "<unnamed>"}");

                if (match.Stage == NativeShaderStage.Pixel
                    && match.ContainerSha256 == DepthDownsampleCompiler.ContainerHash
                    && DepthDownsampleCompiler.TryTranslate(
                        container: match.Container,
                        source: out var _))
                {
                    var code = ReadCaptureMetadata(
                        directory: request.Directory,
                        capture: request.Capture,
                        filename: $"{request.Slot}-code.bin",
                        field: "cachedCode",
                        writer: TextWriter.Null);

                    var bindings = ReadCaptureMetadata(
                        directory: request.Directory,
                        capture: request.Capture,
                        filename: $"{request.Slot}-metadata.bin",
                        field: "cachedBindings",
                        writer: TextWriter.Null);

                    var cachedProgramVerified = DepthDownsampleCompiler.HasVerifiedCachedProgram(
                        code: code,
                        bindings: bindings);

                    writer.Write(
                        value:
                        $" lowering=VerifiedDepthDownsampleMaxPixel cachedProgramVerified={cachedProgramVerified}");
                }

                resolved++;
            }

            writer.WriteLine();
        }

        var unresolved = requests.Count - resolved;

        writer.WriteLine(
            value: $"Pipeline archive stages resolved={resolved} unresolved={unresolved} unsupported={unsupported}.");

        return unresolved == 0 && unsupported == 0
            ? 0
            : 1;
    }

    private static void WriteGraphicsOutputs(
        string directory,
        string capture,
        TextWriter writer)
    {
        var metadata = ReadCaptureMetadata(
            directory: directory,
            capture: capture,
            filename: "outputs.bin",
            field: "outputMetadata",
            writer: writer);

        if (metadata is null)
        {
            return;
        }

        if (!CachedGraphicsOutputReader.TryRead(
                metadata: metadata,
                layout: out var layout)
            || layout is null)
        {
            writer.WriteLine(value: $"capture={capture} outputMetadata=MalformedOrUnsupported");

            return;
        }

        writer.WriteLine(
            value:
            $"capture={capture} rtvs=[{string.Join(separator: ",", values: layout.RenderTargetFormats.ToArray())}] "
            + $"dsv={layout.DepthFormat} topology={layout.Topology} modifiers=0x{layout.TopologyModifiers:X} "
            + $"samples={layout.SampleCount} vertexInputs={layout.VertexInputCount}");
    }

    private static void WriteComputeDispatch(
        string directory,
        string capture,
        TextWriter writer)
    {
        var metadata = ReadCaptureMetadata(
            directory: directory,
            capture: capture,
            filename: "state.bin",
            field: "dispatchMetadata",
            writer: writer);

        if (metadata is null)
        {
            return;
        }

        if (!CachedComputeDispatchLayout.TryRead(
                state: metadata,
                dispatch: out var dispatch))
        {
            writer.WriteLine(value: $"capture={capture} dispatchMetadata=MalformedOrUnsupported");

            return;
        }

        writer.WriteLine(
            value:
            $"capture={capture} threads={dispatch.ThreadsX}x{dispatch.ThreadsY}x{dispatch.ThreadsZ} wave32={dispatch.Wave32}");
    }

    private static byte[]? ReadCaptureMetadata(
        string directory,
        string capture,
        string filename,
        string field,
        TextWriter writer)
    {
        var path = Path.Combine(
            path1: directory,
            path2: filename);

        if (!File.Exists(path: path))
        {
            writer.WriteLine(value: $"capture={capture} {field}=Missing");

            return null;
        }

        if (new FileInfo(fileName: path).Length > MaximumOutputMetadataBytes)
        {
            writer.WriteLine(value: $"capture={capture} {field}=OverBudget");

            return null;
        }

        return ReadBoundedFile(
            path: path,
            maximumBytes: MaximumOutputMetadataBytes);
    }

    private static NativeShaderStage? StageForSlot(
        bool graphics,
        int slot)
    {
        return (graphics, slot) switch
        {
            (false, 0) => NativeShaderStage.Compute,
            (true, 0) => NativeShaderStage.Pixel,
            (true, 1) => NativeShaderStage.Vertex,
            (true, 2) => NativeShaderStage.Mesh,
            var _ => null
        };
    }

    private static bool TryReadCodeIdentity(
        string path,
        out ShaderProgramIdentity identity)
    {
        identity = default(ShaderProgramIdentity);

        using var stream = File.OpenRead(path: path);

        if (stream.Length < ShaderProgramIdentity.ByteCount)
        {
            return false;
        }

        Span<byte> prefix = stackalloc byte[ShaderProgramIdentity.ByteCount];
        stream.ReadExactly(buffer: prefix);

        return ShaderProgramIdentity.TryRead(
            code: prefix,
            identity: out identity);
    }

    private static byte[] ReadBoundedFile(
        string path,
        int maximumBytes)
    {
        using var stream = File.OpenRead(path: path);
        var length = stream.Length;

        if (length > maximumBytes)
        {
            throw new InvalidDataException(message: $"File exceeds the {maximumBytes}-byte input budget: {path}");
        }

        var data = GC.AllocateUninitializedArray<byte>(length: (int)length);
        stream.ReadExactly(buffer: data);

        return data;
    }
}
