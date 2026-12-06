// /*
//  * @file GraphicsTimingScope.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Diagnostics\Models\GraphicsTimingScope.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using System.Diagnostics;
using GraphicsDevice = IraRationis.Graphics.ConsoleGraphicsDevice.ConsoleGraphicsDevice;

namespace IraRationis.Graphics.Diagnostics.Models;

internal readonly struct GraphicsTimingScope(
    GraphicsStage stage,
    long started,
    bool enabled,
    CpuSample cpuSample)
    : IDisposable
{
    public void Dispose()
    {
        if (!enabled)
        {
            return;
        }

        var now = Stopwatch.GetTimestamp();

        GraphicsDevice.EndCpuSample(
            stage: stage,
            sample: cpuSample);

        GraphicsDevice.RecordTiming(
            stage: stage,
            ticks: now - started);

        Interlocked.Decrement(location: ref GraphicsDevice.GraphicsTimingCounters[(int)stage].Active);

        if (stage == GraphicsStage.PresentX)
        {
            Interlocked.Exchange(
                location1: ref GraphicsDevice.LastPresentExit,
                value: now);
        }
    }
}
