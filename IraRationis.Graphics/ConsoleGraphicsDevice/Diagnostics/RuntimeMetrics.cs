// SPDX-License-Identifier: GPL-3.0-or-later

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
        Environment.GetEnvironmentVariable("IRX_VERBOSE_GRAPHICS") == "1";
    private static readonly ConcurrentDictionary<(string File, int Line), GraphicsTraceCounter> GraphicsTraceCounts =
        new();
    private static readonly object RuntimeMetricsGate = new();
    private static readonly Lock PresentCadenceGate = new();
    private static Timer? _runtimeMetricsTimer;
    internal static long _fenceCreations, _fenceReuses, _fenceWaits, _fenceTicks;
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
        Environment.GetEnvironmentVariable("IRX_SAMPLE_GRAPHICS_LOGS") == "1",
        Environment.GetEnvironmentVariable("IRX_SOURCE_LIST_SAMPLING") == "1",
        EnableVerboseGraphics);

    private static void TraceListCreation(uint kind)
    {
        if (!SuccessLogSampling.ShouldEmitCommandList(kind, out var sampledKindCount))
        {
            return;
        }

        Console.Error.WriteLine(sampledKindCount == 0
            ? $"[graphics] Command list type {kind} created."
            : $"[graphics] IRX-R69-LIST: kind={kind}; created={sampledKindCount}.");
    }

    // Only repetitive success messages use this method. Failures, first-use
    // markers and correctness evidence retain their original logging paths.
    private static void TraceGraphicsSuccess(string message, [CallerFilePath] string file = "",
        [CallerLineNumber] int line = 0)
    {
        if (EnableVerboseGraphics)
        {
            Console.Error.WriteLine(message);

            return;
        }

        var counter = GraphicsTraceCounts.GetOrAdd((file, line), static _ => new GraphicsTraceCounter());
        var count = Interlocked.Increment(ref counter.Count);

        if (GraphicsLogSampling.IsSample(count))
        {
            Console.Error.WriteLine(message);
        }
    }

    internal static void RecordFenceWait(long ticks)
    {
        Interlocked.Add(ref _fenceTicks, ticks);

        Interlocked.Increment(ref _fenceWaits);

        EnsureRuntimeMetricsTimer();
    }

    private static void RecordGuestWait(long ticks)
    {
        Interlocked.Add(ref _guestWaitTicks, ticks);

        Interlocked.Increment(ref _guestWaits);

        EnsureRuntimeMetricsTimer();
    }

    private static void RecordPresent(int resultCode, long started, long completed)
    {
        lock (PresentCadenceGate)
        {
            _presentTicks += completed - started;

            Interlocked.Increment(ref _presentAttempts);

            if (resultCode == 0)
            {
                Interlocked.Increment(ref _presentSuccesses);

                if (_lastSuccessfulPresent != 0)
                {
                    var elapsedTicks = completed - _lastSuccessfulPresent;

                    _maximumPresentGap = Math.Max(_maximumPresentGap, elapsedTicks);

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
        if (Volatile.Read(ref _runtimeMetricsTimer) is not null)
        {
            return;
        }

        lock (RuntimeMetricsGate)
        {
            if (_runtimeMetricsTimer is null)
            {
                _lastRuntimeMetricsReport = Stopwatch.GetTimestamp();

                Volatile.Write(ref _runtimeMetricsTimer,
                    new Timer(static _ => ReportRuntimeMetrics(), null, RuntimeMetricsPeriodMilliseconds,
                        RuntimeMetricsPeriodMilliseconds));
            }
        }
    }

    private static void ReportRuntimeMetrics()
    {
        var now = Stopwatch.GetTimestamp();

        if (now - Volatile.Read(ref _lastRuntimeMetricsReport) <
            MinimumRuntimeMetricsIntervalSeconds * Stopwatch.Frequency
            || !Monitor.TryEnter(RuntimeMetricsGate))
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

            var waits = Interlocked.Read(ref _fenceWaits);
            var ticks = Interlocked.Read(ref _fenceTicks);
            var guestWaits = Interlocked.Read(ref _guestWaits);
            var guestTicks = Interlocked.Read(ref _guestWaitTicks);
            var guestWaitMs = (guestTicks - _previousGuestWaitTicks) * 1000.0 / Stopwatch.Frequency;
            var draws = Interlocked.Read(ref _draws);
            var dispatches = Interlocked.Read(ref _dispatches);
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

            Console.Error.WriteLine(FormattableString.Invariant(
                $"[performance] IRX-R24: interval={elapsed:F2}s; presentRate={(successes - _previousSuccesses) / elapsed:F2}/s; presents={successes}; attempts={attemptDelta}; draws={draws - _previousDraws}; dispatches={dispatches - _previousDispatches}; fenceWaits={waitDelta}; fenceMsTotal={waitMs:F1}; fenceMsAvg={(waitDelta == 0 ? 0 : waitMs / waitDelta):F3}; guestWaits={guestWaits - _previousGuestWaits}; guestWaitMsTotal={guestWaitMs:F1}; presentMsAvg={(attemptDelta == 0 ? 0 : presentMs / attemptDelta):F3}; fencesCreated={Interlocked.Read(ref _fenceCreations)}; fenceReuses={Interlocked.Read(ref _fenceReuses)}."));

            if (maximumPresentGap > 0)
            {
                Console.Error.WriteLine(FormattableString.Invariant(
                    $"[performance] Present cadence: presents={successes}; maxGapMs={Stopwatch.GetElapsedTime(0, maximumPresentGap).TotalMilliseconds:F2}; gapsOver50Ms={presentGapsOver50Milliseconds}; gapsOver100Ms={presentGapsOver100Milliseconds}."));
            }

            if (SuccessLogSampling.Enabled)
            {
                Console.Error.WriteLine(SuccessLogSampling.FormatSummary());
            }

            if (SkipEmptyDrawSegments)
            {
                Console.Error.WriteLine(
                    $"[performance] Empty draw preparation segments skipped: {Interlocked.Read(ref _skippedEmptyDrawSegments)}.");
            }

            if (ReuseStateOnlyMemorySegments)
            {
                Console.Error.WriteLine(
                    $"[performance] State-only memory segments reused: {Interlocked.Read(ref _reusedStateOnlyMemorySegments)}.");
            }

            if (EnableBatchedTextureUploads)
            {
                Console.Error.WriteLine(
                    $"[performance] Texture upload queue submissions saved: {Interlocked.Read(ref _textureUploadSubmitsSaved)}.");
            }

            if (EnableOrderedLutDispatch)
            {
                Console.Error.WriteLine($"[performance] Ordered LUT dispatch: " +
                                        $"reusedSegmentFences={Interlocked.Read(ref _lutSegmentFencesReused)}; " +
                                        $"fallbackFences={Interlocked.Read(ref _lutFallbackFences)}.");
            }

            var rectangleUploads = Interlocked.Read(ref _rectangleUploadSlices);

            if (rectangleUploads != 0)
            {
                Console.Error.WriteLine($"[performance] Rectangle uploads: paged={UseRectangleUploadPages}; " +
                                        $"slices={rectangleUploads}; resources={Interlocked.Read(ref _rectangleUploadAllocations)}; "
                                        +
                                        $"resourceBytes={Interlocked.Read(ref _rectangleUploadAllocatedBytes)}; " +
                                        $"largePaged={UseLargeRectangleUploadPages}; largePages={Interlocked.Read(ref _largeRectangleUploadPages)}; "
                                        +
                                        $"largeReuses={Interlocked.Read(ref _largeRectangleUploadReuses)}; " +
                                        $"largeFallbacks={Interlocked.Read(ref _largeRectangleUploadFallbacks)}; " +
                                        $"recycling={RectangleUploadPool is not null}; recycledBuffers={Interlocked.Read(ref _recycledRectangleUploadBuffers)}; "
                                        +
                                        $"recycled64KiBPages={Interlocked.Read(ref _recycledRectangleUploadPages)}.");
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

            Volatile.Write(ref _lastRuntimeMetricsReport, now);
        }
        catch (Exception)
        {
            // A closed diagnostic stream must not terminate execution.
        }
        finally
        {
            Monitor.Exit(RuntimeMetricsGate);
        }
    }
}
