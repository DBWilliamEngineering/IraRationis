// /*
//  * @file CachedComputeArchivePreparation.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Cli\Commands\CachedComputeArchivePreparation.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

/*
 * @file CachedComputeArchivePreparation.cs
 * @description Loads verified shader containers before entering the guest's cached compute creation path.
 * @author Damon William
 * @date 2026-11-28
 */

using IraRationis.Game.Archives;
using GraphicsDevice = IraRationis.Graphics.ConsoleGraphicsDevice.ConsoleGraphicsDevice;

namespace IraRationis.Cli.Commands;

internal static class CachedComputeArchivePreparation
{
    private const int MaximumLutContainerBytes = 64 * 1024;

    private const string ShaderArchiveName = "shaders.rpf";

    private const string EnableCachedComputeEnvironment = "IRX_CACHED_COMPUTE_PIPELINES";

    internal static void Prepare(
        string titleDirectory,
        TextWriter writer)
    {
        if (Environment.GetEnvironmentVariable(variable: EnableCachedComputeEnvironment) != "1")
        {
            return;
        }

        try
        {
            using var archive = File.OpenRead(
                path: Path.Combine(
                    path1: titleDirectory,
                    path2: ShaderArchiveName));

            var count = GraphicsDevice.ConfigureCachedComputePrograms(
                readArchiveContainer: markerOffset =>
                    Sgd5.ReadPayloadAt(
                        file: archive,
                        markerOffset: markerOffset,
                        maximumPayloadBytes: MaximumLutContainerBytes));

            writer.WriteLine(value: $"[graphics] Verified cached compute source containers={count}.");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            writer.WriteLine(value: $"[graphics] Cached compute archive preparation unavailable: {exception.Message}");
        }
    }
}
