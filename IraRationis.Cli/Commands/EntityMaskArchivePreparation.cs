// /*
//  * @file EntityMaskArchivePreparation.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Cli\Commands\EntityMaskArchivePreparation.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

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

    internal static void Prepare(
        string titleDirectory,
        TextWriter writer)
    {
        if (Environment.GetEnvironmentVariable(variable: EnableEnvironment) != "1")
        {
            return;
        }

        try
        {
            using var archive = File.OpenRead(
                path: Path.Combine(
                    path1: titleDirectory,
                    path2: ShaderArchiveName));

            var verified = GraphicsDevice.ConfigureEntityMaskClearDepth(
                readArchiveContainer: markerOffset =>
                    Sgd5.ReadPayloadAt(
                        file: archive,
                        markerOffset: markerOffset,
                        maximumPayloadBytes: MaximumShaderContainerBytes));

            writer.WriteLine(value: $"[graphics] EntityMask clear and depth-copy archive verified={verified}.");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            writer.WriteLine(value: $"[graphics] EntityMask archive preparation unavailable: {exception.Message}");
        }
    }
}
