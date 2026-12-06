// /*
//  * @file ArchiveCommand.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Cli\Commands\ArchiveCommand.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

using IraRationis.Game.Archives;

namespace IraRationis.Cli.Commands;

internal static class ArchiveCommand
{
    public static void Execute(
        ReadOnlyMemory<byte> data,
        TextWriter output)
    {
        var count = 0;

        foreach (var record in Sgd5.Records(file: data))
        {
            var bytes = record.Unpack();

            var description = bytes is null
                ? "invalid deflate stream"
                : $"{bytes.Length} bytes";

            output.WriteLine(
                value: $"0x{record.Offset:X8} {record.Kind:X2} {record.Name ?? "<unnamed>"}: {description}");

            count++;
        }

        output.WriteLine(value: $"Shader records: {count}");
    }
}
