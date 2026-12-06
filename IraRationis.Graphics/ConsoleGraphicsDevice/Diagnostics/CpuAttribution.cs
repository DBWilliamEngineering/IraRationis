// /*
//  * @file CpuAttribution.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Diagnostics\CpuAttribution.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using IraRationis.Graphics.Diagnostics.Models;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static partial class ConsoleGraphicsDevice
{
    private const int CpuSampleStride = 64;

    private static readonly bool EnableCpuSampling = OperatingSystem.IsWindows()
        && Environment.GetEnvironmentVariable(variable: "IRX_PROFILE_HOST_CPU") == "1";

    private static readonly CpuCounter[] CpuCounters = CreateCpuCounters();

    [LibraryImport(
         libraryName: "kernel32.dll",
         EntryPoint = "GetThreadTimes"), DefaultDllImportSearchPaths(paths: DllImportSearchPath.System32)]
    private static partial int GetThreadTimes(
        nint thread,
        out long creation,
        out long exit,
        out long kernel,
        out long user);

    [LibraryImport(
         libraryName: "kernel32.dll",
         EntryPoint = "GetCurrentThreadId"), DefaultDllImportSearchPaths(paths: DllImportSearchPath.System32)]
    private static partial uint GetThreadId();

    private static CpuCounter[] CreateCpuCounters()
    {
        var counters = new CpuCounter[(int)GraphicsStage.Count];

        for (var index = 0; index < counters.Length; index++)
        {
            counters[index] = new CpuCounter();
        }

        return counters;
    }

    private static bool TryReadCpu(
        out long ticks)
    {
        ticks = 0;

        // Windows pseudo-handle for the calling thread. No handle ownership.
        if (GetThreadTimes(
                thread: -2,
                creation: out var _,
                exit: out var _,
                kernel: out var kernel,
                user: out var user)
            == 0
            || kernel < 0
            || user < 0
            || kernel > long.MaxValue - user)
        {
            return false;
        }

        ticks = kernel + user;

        return true;
    }

    private static CpuSample BeginCpuSample(
        GraphicsStage stage)
    {
        if (!EnableCpuSampling)
        {
            return default(CpuSample);
        }

        var counter = CpuCounters[(int)stage];
        var call = Interlocked.Increment(location: ref counter.Calls);

        if (call != 1 && (call & (CpuSampleStride - 1)) != 0)
        {
            return default(CpuSample);
        }

        if (!TryReadCpu(ticks: out var ticks))
        {
            Interlocked.Increment(location: ref counter.Failed);

            return default(CpuSample);
        }

        return new CpuSample(
            ThreadId: GetThreadId(),
            CpuTicks: ticks,
            WallTimestamp: Stopwatch.GetTimestamp());
    }

    internal static void EndCpuSample(
        GraphicsStage stage,
        CpuSample sample)
    {
        if (sample.ThreadId == 0)
        {
            return;
        }

        var counter = CpuCounters[(int)stage];
        var now = Stopwatch.GetTimestamp();

        if (GetThreadId() != sample.ThreadId
            || !TryReadCpu(ticks: out var ticks)
            || ticks < sample.CpuTicks
            || now < sample.WallTimestamp)
        {
            Interlocked.Increment(location: ref counter.Failed);

            return;
        }

        Interlocked.Add(
            location1: ref counter.CpuTicks,
            value: ticks - sample.CpuTicks);

        Interlocked.Add(
            location1: ref counter.WallTicks,
            value: now - sample.WallTimestamp);

        Volatile.Write(
            location: ref counter.LastSampleThreadId,
            value: sample.ThreadId);

        Interlocked.Increment(location: ref counter.Completed);
    }

    private static void ReportCpuSamples()
    {
        if (!EnableCpuSampling)
        {
            return;
        }

        var report =
            new StringBuilder(
                value: "[performance] IRX-R71-HOST-CPU: cumulative=True; inclusive=True; approximate=True; stride=64;");

        for (var index = 0; index < CpuCounters.Length; index++)
        {
            var counter = CpuCounters[index];
            var calls = Interlocked.Read(location: ref counter.Calls);

            if (calls == 0)
            {
                continue;
            }

            var completed = Interlocked.Read(location: ref counter.Completed);
            var failed = Interlocked.Read(location: ref counter.Failed);
            var cpu = Interlocked.Read(location: ref counter.CpuTicks) / (double)TimeSpan.TicksPerMillisecond;
            var wall = Interlocked.Read(location: ref counter.WallTicks) * 1000.0 / Stopwatch.Frequency;
            var threadId = Volatile.Read(location: ref counter.LastSampleThreadId);

            report.Append(
                value: FormattableString.Invariant(
                    formattable:
                    $" {(GraphicsStage)index}[calls={calls},samples={completed},failed={failed},cpuMs={cpu:F3},wallMs={wall:F3},lastSampleTid=0x{threadId:X}];"));
        }

        LogPerformance(message: report.ToString());
    }
}
