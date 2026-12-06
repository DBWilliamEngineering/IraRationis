// /*
//  * @file RuntimeStartupObservation.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Cli\Diagnostics\RuntimeStartupObservation.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

using System.Diagnostics;
using System.Globalization;
using IraRationis.Cli.Diagnostics.Models;
using IraRationis.Graphics.ConsoleGraphicsDevice;
using IraRationis.Graphics.Diagnostics.Models;

namespace IraRationis.Cli.Diagnostics;

/// <summary>
///     Opt-in, read-only startup evidence for one runtime invocation. No account,
///     entitlement, authentication, guest memory or input state is modified.
/// </summary>
internal sealed class RuntimeStartupObservation : IDisposable
{
    private static RuntimeStartupObservation? _active;

    private readonly StartupGraphicsSnapshot _baseline;

    private readonly long _started = Stopwatch.GetTimestamp();

    private readonly Timer _timer;

    private long _boundImages;

    private int _disposed;

    private long _missingImports;

    private int _phase;

    private int _reporting;

    private long _sampleCalls;

    private long _sampleCompleted;

    private long _sampleFailed;

    private RuntimeStartupObservation()
    {
        _baseline = ConsoleGraphicsDevice.CaptureStartupGraphics();

        _timer = new Timer(
            callback: static state => ((RuntimeStartupObservation)state!).Report(),
            state: this,
            dueTime: Timeout.Infinite,
            period: Timeout.Infinite);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(
                location1: ref _disposed,
                value: 1)
            != 0)
        {
            return;
        }

        _ = Interlocked.CompareExchange(
            location1: ref _active,
            value: null,
            comparand: this);

        // Wait for an in-progress timer callback before the final report.
        _timer
            .DisposeAsync()
            .AsTask()
            .GetAwaiter()
            .GetResult();

        Report();
    }

    internal static RuntimeStartupObservation? Begin()
    {
        if (Environment.GetEnvironmentVariable(variable: "IRX_STARTUP_OBSERVATION") != "1")
        {
            return null;
        }

        var observation = new RuntimeStartupObservation();

        if (Interlocked.CompareExchange(
                location1: ref _active,
                value: observation,
                comparand: null) is not null)
        {
            observation._timer.Dispose();

            throw new InvalidOperationException(message: "A startup observation is already active.");
        }

        observation.Report();

        _ = observation._timer.Change(
            dueTime: 2000,
            period: 2000);

        return observation;
    }

    internal void Mark(
        StartupPhase phase)
    {
        Volatile.Write(
            location: ref _phase,
            value: (int)phase);

        Report();
    }

    internal void RecordBinding(
        int missing)
    {
        Interlocked.Add(
            location1: ref _missingImports,
            value: missing);

        Interlocked.Increment(location: ref _boundImages);
    }

    internal static void RecordSampleRequested()
    {
        var observation = Volatile.Read(location: ref _active);

        if (observation is not null)
        {
            Interlocked.Increment(location: ref observation._sampleCalls);
        }
    }

    internal static void RecordSampleResult(
        bool success)
    {
        var observation = Volatile.Read(location: ref _active);

        if (observation is null)
        {
            return;
        }

        if (success)
        {
            Interlocked.Increment(location: ref observation._sampleCompleted);
        }
        else
        {
            Interlocked.Increment(location: ref observation._sampleFailed);
        }
    }

    private void Report()
    {
        if (Interlocked.CompareExchange(
                location1: ref _reporting,
                value: 1,
                comparand: 0)
            != 0)
        {
            return;
        }

        try
        {
            var graphics = ConsoleGraphicsDevice.CaptureStartupGraphics();
            var phase = (StartupPhase)Volatile.Read(location: ref _phase);

            var elapsed = Stopwatch.GetElapsedTime(startingTimestamp: _started)
                .TotalMilliseconds;

            Console.Error.WriteLine(
                value: string.Create(
                    provider: CultureInfo.InvariantCulture,
                    handler:
                    $"[startup] IRX-R54: elapsedMs={elapsed:F0}; phase={phase}; boundImages={Interlocked.Read(location: ref _boundImages)}; missingImports={Interlocked.Read(location: ref _missingImports)}; draws={graphics.Draws - _baseline.Draws}; dispatches={graphics.Dispatches - _baseline.Dispatches}; presentAttempts={graphics.PresentAttempts - _baseline.PresentAttempts}; presentSuccesses={graphics.PresentSuccesses - _baseline.PresentSuccesses}; fenceWaits={graphics.FenceWaits - _baseline.FenceWaits}; guestWaits={graphics.GuestWaits - _baseline.GuestWaits}; authoredMediaRequests={Interlocked.Read(location: ref _sampleCalls)}; authoredMediaCompleted={Interlocked.Read(location: ref _sampleCompleted)}; authoredMediaFailed={Interlocked.Read(location: ref _sampleFailed)}; accountLifecycle=notObserved; guestMediaLifecycle=notObserved; pixelContent=unverified."));
        }
        catch (Exception)
        {
            // Diagnostic output must not change the runtime result.
        }
        finally
        {
            Volatile.Write(
                location: ref _reporting,
                value: 0);
        }
    }
}
