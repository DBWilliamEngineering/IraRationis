// /*
//  * @file ConsoleConfiguration.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Device\ConsoleConfiguration.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

namespace IraRationis.Graphics.Device;

public static class ConsoleConfiguration
{
    private const ulong GiB = 1UL << 30;

    private static int _current;

    public static ConsoleModel Current
    {
        get
        {
            return (ConsoleModel)Volatile.Read(location: ref _current);
        }

        set
        {
            Volatile.Write(
                location: ref _current,
                value: (int)value);
        }
    }

    public static (ulong GpuOptimal, ulong Standard) GetTitleMemory(
        ConsoleModel model)
    {
        return model switch
        {
            ConsoleModel.SeriesX => (10 * GiB, 7 * GiB / 2),
            ConsoleModel.SeriesS => (0UL, 7_776UL << 20),
            var _ => throw new ArgumentOutOfRangeException(paramName: nameof(model))
        };
    }

    public static string GetName(
        ConsoleModel model)
    {
        return model switch
        {
            ConsoleModel.SeriesX => "Xbox Series X",
            ConsoleModel.SeriesS => "Xbox Series S",
            var _ => throw new ArgumentOutOfRangeException(paramName: nameof(model))
        };
    }
}
