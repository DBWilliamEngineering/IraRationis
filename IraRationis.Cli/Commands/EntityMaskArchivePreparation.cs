/*
 * @file EntityMaskArchivePreparation.cs
 * @description Loads the verified EntityMask shader pair from the installed title's archive.
 * @author Damon William
 * @date 2026-11-29
 */

using IraRationis.Game.Archives;
using GraphicsDevice = IraRationis.Graphics.ConsoleGraphicsDevice.ConsoleGraphicsDevice;

namespace IraRationis.Cli.Commands;

internal static class EntityMaskArchivePreparation
{
    private const string EnableEnvironment = "IRX_ENABLE_ENTITY_MASK_CLEAR_DEPTH";
    private const string ShaderArchiveName = "shaders.rpf";
    private const int MaximumShaderContainerBytes = 64 * 1024;

    internal static void Prepare(string titleDirectory, TextWriter writer)
    {
        if (Environment.GetEnvironmentVariable(EnableEnvironment) != "1")
        {
            return;
        }

        try
        {
            using var archive = File.OpenRead(Path.Combine(titleDirectory, ShaderArchiveName));
            var verified = GraphicsDevice.ConfigureEntityMaskClearDepth(markerOffset =>
                Sgd5.ReadPayloadAt(archive, markerOffset, MaximumShaderContainerBytes));
            writer.WriteLine($"[graphics] EntityMask clear and depth-copy archive verified={verified}.");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            writer.WriteLine($"[graphics] EntityMask archive preparation unavailable: {exception.Message}");
        }
    }
}
