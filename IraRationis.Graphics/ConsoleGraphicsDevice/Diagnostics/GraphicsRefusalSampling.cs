// SPDX-License-Identifier: GPL-3.0-or-later

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private static readonly bool TraceEveryGraphicsRefusal =
        Environment.GetEnvironmentVariable("IRX_TRACE_ALL_GRAPHICS_REFUSALS") == "1";
    private static long _computeContractRefusals;
    private static long _rectangleContractRefusals;
    private static long _vertexFetchContractRefusals;
    private static long _textureCopyRefusals;
    private static long _colorRegionCompletions;

    private static bool ShouldReportGraphicsRefusal(ref long counter, out long count)
    {
        count = Interlocked.Increment(ref counter);

        return !AllowIncompleteOperations || TraceEveryGraphicsRefusal ||
               count <= 4 || (count & (count - 1)) == 0;
    }
}
