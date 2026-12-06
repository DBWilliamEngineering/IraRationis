// /*
//  * @file ShaderWarmCommand.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Cli\Commands\ShaderWarmCommand.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

using GraphicsDevice = IraRationis.Graphics.ConsoleGraphicsDevice.ConsoleGraphicsDevice;

namespace IraRationis.Cli.Commands;

internal static class ShaderWarmCommand
{
    internal static int Execute(
        string[] args,
        TextWriter output)
    {
        if (args.Length is < 1 or > 2)
        {
            output.WriteLine(value: "Usage: irx shader-warm <cache-directory> [trusted-host-request-directory]");

            return 2;
        }

        var directory = Path.GetFullPath(path: args[0]);
        Directory.CreateDirectory(path: directory);

        Environment.SetEnvironmentVariable(
            variable: "IRX_HOST_SHADER_DISK_CACHE",
            value: "1");

        Environment.SetEnvironmentVariable(
            variable: "IRX_HOST_SHADER_CACHE_DIR",
            value: directory);

        return GraphicsDevice.WarmHostShaders(
            requestDirectory: args.Length == 2
                ? Path.GetFullPath(path: args[1])
                : null,
            report: output);
    }
}
