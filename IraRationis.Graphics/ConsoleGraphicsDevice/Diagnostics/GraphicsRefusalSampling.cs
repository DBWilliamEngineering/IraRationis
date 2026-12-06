// /*
//  * @file GraphicsRefusalSampling.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Diagnostics\GraphicsRefusalSampling.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static partial class ConsoleGraphicsDevice
{
    private static readonly bool TraceEveryGraphicsRefusal =
        Environment.GetEnvironmentVariable(variable: "IRX_TRACE_ALL_GRAPHICS_REFUSALS") == "1";

    private static long _computeContractRefusals;

    private static long _rectangleContractRefusals;

    private static long _vertexFetchContractRefusals;

    private static long _textureCopyRefusals;

    private static long _colorRegionCompletions;

    private static bool ShouldReportGraphicsRefusal(
        ref long counter,
        out long count)
    {
        count = Interlocked.Increment(location: ref counter);

        return !AllowIncompleteOperations || TraceEveryGraphicsRefusal || count <= 4 || (count & (count - 1)) == 0;
    }
}
