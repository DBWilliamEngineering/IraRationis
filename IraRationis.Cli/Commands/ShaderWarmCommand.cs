// SPDX-License-Identifier: GPL-3.0-or-later

using GraphicsDevice = IraRationis.Graphics.ConsoleGraphicsDevice.ConsoleGraphicsDevice;

namespace IraRationis.Cli.Commands;

internal static class ShaderWarmCommand
{
    internal static int Execute(string[] args, TextWriter output)
    {
        if (args.Length is < 1 or > 2)
        {
            output.WriteLine("Usage: irx shader-warm <cache-directory> [trusted-host-request-directory]");

            return 2;
        }

        var directory = Path.GetFullPath(args[0]);
        Directory.CreateDirectory(directory);
        Environment.SetEnvironmentVariable("IRX_HOST_SHADER_DISK_CACHE", "1");
        Environment.SetEnvironmentVariable("IRX_HOST_SHADER_CACHE_DIR", directory);

        return GraphicsDevice.WarmHostShaders(args.Length == 2 ? Path.GetFullPath(args[1]) : null, output);
    }
}
