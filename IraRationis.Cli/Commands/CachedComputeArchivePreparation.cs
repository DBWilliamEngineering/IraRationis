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

    internal static void Prepare(string titleDirectory, TextWriter writer)
    {
        if (Environment.GetEnvironmentVariable(EnableCachedComputeEnvironment) != "1")
        {
            return;
        }

        try
        {
            using var archive = File.OpenRead(Path.Combine(titleDirectory, ShaderArchiveName));
            var count = GraphicsDevice.ConfigureCachedComputePrograms(markerOffset =>
                Sgd5.ReadPayloadAt(archive, markerOffset, MaximumLutContainerBytes));

            writer.WriteLine($"[graphics] Verified cached compute source containers={count}.");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            writer.WriteLine($"[graphics] Cached compute archive preparation unavailable: {exception.Message}");
        }
    }
}
