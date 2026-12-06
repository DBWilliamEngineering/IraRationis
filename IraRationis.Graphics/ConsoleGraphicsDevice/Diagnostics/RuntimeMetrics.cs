// /*
//  * @file RuntimeMetrics.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Diagnostics\RuntimeMetrics.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using IraRationis.Graphics.Diagnostics;
using IraRationis.Graphics.Diagnostics.Models;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static partial class ConsoleGraphicsDevice
{
    private const int RuntimeMetricsPeriodMilliseconds = 2_000;

    private const int MinimumRuntimeMetricsIntervalSeconds = 1;

    private static readonly long FiftyMillisecondGapTicks = Stopwatch.Frequency * 50 / TimeSpan.MillisecondsPerSecond;

    private static readonly long HundredMillisecondGapTicks =
        Stopwatch.Frequency * 100 / TimeSpan.MillisecondsPerSecond;
    internal static readonly bool EnableVerboseGraphics =
        Environment.GetEnvironmentVariable(variable: "IRX_VERBOSE_GRAPHICS") == "1";
    private static readonly ConcurrentDictionary<(string File, int Line), GraphicsTraceCounter> GraphicsTraceCounts =
        new();

    private static readonly object RuntimeMetricsGate = new();

    private static readonly Lock PresentCadenceGate = new();

    private static Timer? _runtimeMetricsTimer;

    internal static long FenceCreations, FenceReuses, FenceWaits, FenceTicks;

    private static long _guestWaits, _guestWaitTicks, _previousGuestWaits, _previousGuestWaitTicks;

    private static long _draws, _dispatches, _presentAttempts, _presentSuccesses, _presentTicks;

    private static long _lastRuntimeMetricsReport = Stopwatch.GetTimestamp();

    private static long _previousWaits, _previousTicks, _previousDraws, _previousDispatches;

    private static long _previousAttempts, _previousSuccesses, _previousPresentTicks;

    private static long _lastSuccessfulPresent;

    private static long _maximumPresentGap;

    private static long _presentGapsOver50Milliseconds;

    private static long _presentGapsOver100Milliseconds;

    private static readonly GraphicsLogSampling SuccessLogSampling = new(
        sampleGraphics: Environment.GetEnvironmentVariable(variable: "IRX_SAMPLE_GRAPHICS_LOGS") == "1",
        sampleListKinds: Environment.GetEnvironmentVariable(variable: "IRX_SOURCE_LIST_SAMPLING") == "1",
        verbose: EnableVerboseGraphics);

    private static void TraceListCreation(
        uint kind)
    {
        if (!SuccessLogSampling.ShouldEmitCommandList(
                kind: kind,
                sampledKindCount: out var sampledKindCount))
        {
            return;
        }

        Console.Error.WriteLine(
            value: sampledKindCount == 0
                ? $"[graphics] Command list type {kind} created."
                : $"[graphics] IRX-R69-LIST: kind={kind}; created={sampledKindCount}.");
    }

    // Only repetitive success messages use this method. Failures, first-use
    // markers and correctness evidence retain their original logging paths.
    private static void TraceGraphicsSuccess(
        string message,
        [CallerFilePath] string file = "",
        [CallerLineNumber] int line = 0)
    {
        if (EnableVerboseGraphics)
        {
            Console.Error.WriteLine(value: message);

            return;
        }

        var counter = GraphicsTraceCounts.GetOrAdd(
            key: (file, line),
            valueFactory: static _ => new GraphicsTraceCounter());

        var count = Interlocked.Increment(location: ref counter.Count);

        if (GraphicsLogSampling.IsSample(count: count))
        {
            Console.Error.WriteLine(value: message);
        }
    }

    internal static void RecordFenceWait(
        long ticks)
    {
        Interlocked.Add(
            location1: ref FenceTicks,
            value: ticks);

        Interlocked.Increment(location: ref FenceWaits);

        EnsureRuntimeMetricsTimer();
    }

    private static void RecordGuestWait(
        long ticks)
    {
        Interlocked.Add(
            location1: ref _guestWaitTicks,
            value: ticks);

        Interlocked.Increment(location: ref _guestWaits);

        EnsureRuntimeMetricsTimer();
    }

    private static void RecordPresent(
        int resultCode,
        long started,
        long completed)
    {
        lock (PresentCadenceGate)
        {
            _presentTicks += completed - started;

            Interlocked.Increment(location: ref _presentAttempts);

            if (resultCode == 0)
            {
                Interlocked.Increment(location: ref _presentSuccesses);

                if (_lastSuccessfulPresent != 0)
                {
                    var elapsedTicks = completed - _lastSuccessfulPresent;

                    _maximumPresentGap = Math.Max(
                        val1: _maximumPresentGap,
                        val2: elapsedTicks);

                    if (elapsedTicks > FiftyMillisecondGapTicks)
                    {
                        _presentGapsOver50Milliseconds++;
                    }

                    if (elapsedTicks > HundredMillisecondGapTicks)
                    {
                        _presentGapsOver100Milliseconds++;
                    }
                }

                _lastSuccessfulPresent = completed;
            }
        }

        EnsureRuntimeMetricsTimer();
    }

    private static void EnsureRuntimeMetricsTimer()
    {
        if (Volatile.Read(location: ref _runtimeMetricsTimer) is not null)
        {
            return;
        }

        lock (RuntimeMetricsGate)
        {
            if (_runtimeMetricsTimer is null)
            {
                _lastRuntimeMetricsReport = Stopwatch.GetTimestamp();

                Volatile.Write(
                    location: ref _runtimeMetricsTimer,
                    value: new Timer(
                        callback: static _ => ReportRuntimeMetrics(),
                        state: null,
                        dueTime: RuntimeMetricsPeriodMilliseconds,
                        period: RuntimeMetricsPeriodMilliseconds));
            }
        }
    }

    private static void ReportRuntimeMetrics()
    {
        var now = Stopwatch.GetTimestamp();

        if (now - Volatile.Read(location: ref _lastRuntimeMetricsReport)
            < MinimumRuntimeMetricsIntervalSeconds * Stopwatch.Frequency
            || !Monitor.TryEnter(obj: RuntimeMetricsGate))
        {
            return;
        }

        try
        {
            now = Stopwatch.GetTimestamp();

            var elapsed = (now - _lastRuntimeMetricsReport) / (double)Stopwatch.Frequency;

            if (elapsed < MinimumRuntimeMetricsIntervalSeconds)
            {
                return;
            }

            var waits = Interlocked.Read(location: ref FenceWaits);
            var ticks = Interlocked.Read(location: ref FenceTicks);
            var guestWaits = Interlocked.Read(location: ref _guestWaits);
            var guestTicks = Interlocked.Read(location: ref _guestWaitTicks);
            var guestWaitMs = (guestTicks - _previousGuestWaitTicks) * 1000.0 / Stopwatch.Frequency;
            var draws = Interlocked.Read(location: ref _draws);
            var dispatches = Interlocked.Read(location: ref _dispatches);
            long attempts;
            long successes;
            long presentTicks;
            long maximumPresentGap;
            long presentGapsOver50Milliseconds;
            long presentGapsOver100Milliseconds;

            lock (PresentCadenceGate)
            {
                attempts = _presentAttempts;
                successes = _presentSuccesses;
                presentTicks = _presentTicks;
                maximumPresentGap = _maximumPresentGap;
                presentGapsOver50Milliseconds = _presentGapsOver50Milliseconds;
                presentGapsOver100Milliseconds = _presentGapsOver100Milliseconds;
                _maximumPresentGap = 0;
                _presentGapsOver50Milliseconds = 0;
                _presentGapsOver100Milliseconds = 0;
            }

            var waitDelta = waits - _previousWaits;
            var attemptDelta = attempts - _previousAttempts;
            var waitMs = (ticks - _previousTicks) * 1000.0 / Stopwatch.Frequency;
            var presentMs = (presentTicks - _previousPresentTicks) * 1000.0 / Stopwatch.Frequency;

            Console.Error.WriteLine(
                value: FormattableString.Invariant(
                    formattable:
                    $"[performance] IRX-R24: interval={elapsed:F2}s; presentRate={(successes - _previousSuccesses) / elapsed:F2}/s; presents={successes}; attempts={attemptDelta}; draws={draws - _previousDraws}; dispatches={dispatches - _previousDispatches}; fenceWaits={waitDelta}; fenceMsTotal={waitMs:F1}; fenceMsAvg={(waitDelta == 0 ? 0 : waitMs / waitDelta):F3}; guestWaits={guestWaits - _previousGuestWaits}; guestWaitMsTotal={guestWaitMs:F1}; presentMsAvg={(attemptDelta == 0 ? 0 : presentMs / attemptDelta):F3}; fencesCreated={Interlocked.Read(location: ref FenceCreations)}; fenceReuses={Interlocked.Read(location: ref FenceReuses)}."));

            if (maximumPresentGap > 0)
            {
                Console.Error.WriteLine(
                    value: FormattableString.Invariant(
                        formattable:
                        $"[performance] Present cadence: presents={successes}; maxGapMs={Stopwatch.GetElapsedTime(startingTimestamp: 0, endingTimestamp: maximumPresentGap).TotalMilliseconds:F2}; gapsOver50Ms={presentGapsOver50Milliseconds}; gapsOver100Ms={presentGapsOver100Milliseconds}."));
            }

            if (SuccessLogSampling.Enabled)
            {
                Console.Error.WriteLine(value: SuccessLogSampling.FormatSummary());
            }

            if (SkipEmptyDrawSegments)
            {
                Console.Error.WriteLine(
                    value:
                    $"[performance] Empty draw preparation segments skipped: {Interlocked.Read(location: ref _skippedEmptyDrawSegments)}.");
            }

            if (ReuseStateOnlyMemorySegments)
            {
                Console.Error.WriteLine(
                    value:
                    $"[performance] State-only memory segments reused: {Interlocked.Read(location: ref _reusedStateOnlyMemorySegments)}.");
            }

            if (EnableBatchedTextureUploads)
            {
                Console.Error.WriteLine(
                    value:
                    $"[performance] Texture upload queue submissions saved: {Interlocked.Read(location: ref _textureUploadSubmitsSaved)}.");
            }

            if (EnableOrderedLutDispatch)
            {
                Console.Error.WriteLine(
                    value: $"[performance] Ordered LUT dispatch: "
                    + $"reusedSegmentFences={Interlocked.Read(location: ref _lutSegmentFencesReused)}; "
                    + $"fallbackFences={Interlocked.Read(location: ref _lutFallbackFences)}.");
            }

            var rectangleUploads = Interlocked.Read(location: ref _rectangleUploadSlices);

            if (rectangleUploads != 0)
            {
                Console.Error.WriteLine(
                    value: $"[performance] Rectangle uploads: paged={UseRectangleUploadPages}; "
                    + $"slices={rectangleUploads}; resources={Interlocked.Read(location: ref _rectangleUploadAllocations)}; "
                    + $"resourceBytes={Interlocked.Read(location: ref _rectangleUploadAllocatedBytes)}; "
                    + $"largePaged={UseLargeRectangleUploadPages}; largePages={Interlocked.Read(location: ref _largeRectangleUploadPages)}; "
                    + $"largeReuses={Interlocked.Read(location: ref _largeRectangleUploadReuses)}; "
                    + $"largeFallbacks={Interlocked.Read(location: ref _largeRectangleUploadFallbacks)}; "
                    + $"recycling={RectangleUploadPool is not null}; recycledBuffers={Interlocked.Read(location: ref _recycledRectangleUploadBuffers)}; "
                    + $"recycled64KiBPages={Interlocked.Read(location: ref _recycledRectangleUploadPages)}.");
            }

            _previousGuestWaits = guestWaits;

            _previousGuestWaitTicks = guestTicks;

            _previousWaits = waits;

            _previousTicks = ticks;

            _previousDraws = draws;

            _previousDispatches = dispatches;

            _previousAttempts = attempts;

            _previousSuccesses = successes;

            _previousPresentTicks = presentTicks;

            Volatile.Write(
                location: ref _lastRuntimeMetricsReport,
                value: now);
        }
        catch (Exception)
        {
            // A closed diagnostic stream must not terminate execution.
        }
        finally
        {
            Monitor.Exit(obj: RuntimeMetricsGate);
        }
    }
}
