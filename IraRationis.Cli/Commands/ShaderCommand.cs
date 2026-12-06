// /*
//  * @file ShaderCommand.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Cli\Commands\ShaderCommand.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

using IraRationis.Shaders.Containers;

namespace IraRationis.Cli.Commands;

internal static class ShaderCommand
{
    public static void Execute(
        byte[] data,
        TextWriter writer)
    {
        var container = ShaderContainer.Parse(memory: data);

        writer.WriteLine(value: $"DXBC {container.Major}.{container.Minor}");

        foreach (var part in container.Parts)
        {
            writer.WriteLine(value: $"{part.FourCc} offset=0x{part.Offset:X} size={part.Data.Length}");

            if (part.FourCc != "DXIL")
            {
                continue;
            }

            var program = DxilProgram.Parse(memory: part.Data);

            writer.WriteLine(
                value:
                $"kind={(ushort)program.Kind} SM={program.Major}.{program.Minor} XDAT={program.HasXdat} xbop={program.HasXbop}");
        }
    }
}
