// /*
//  * @file QueryCalls.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.HLE\Runtime\Diagnostics\RuntimeBridgeTrace\QueryCalls.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.Diagnostics;
using IraRationis.HLE.Interop;
using IraRationis.HLE.Runtime.Diagnostics.Models;

namespace IraRationis.HLE.Runtime.Diagnostics.RuntimeBridgeTrace;

internal sealed partial class RuntimeBridgeTrace
{
    internal const int MaximumQueryKeys = 64;

    internal const int MaximumAdditionalQueryFailures = 32;

    private readonly object _queryGate = new();

    private readonly Dictionary<RuntimeBridgeQueryKey, RuntimeBridgeQuerySeries> _querySeries = [];

    private long _additionalQueryFailures;

    private long _queryFailures;

    private long _queryReportedCalls;

    private long _queryReportedCompletions;

    private long _untrackedQueries;

    internal RuntimeBridgeQueryObservation BeginQuery(
        RuntimeBridgeQueryKey key,
        nint output,
        Func<string>? captureCaller = null)
    {
        var errorState = NativeErrorState.Capture();

        try
        {
            var operationIndex = (int)RuntimeBridgeOperation.QueryApi;
            var globalSequence = Interlocked.Increment(location: ref _startedCounts[operationIndex]);
            var series = FindQuerySeries(key: key);

            var sequence = series is null
                ? 0
                : Interlocked.Increment(location: ref series.Started);

            var selected = IsQuerySample(sequence: sequence);

            var observation = new RuntimeBridgeQueryObservation(
                Id: CreateCallId(
                    operationIndex: operationIndex,
                    sequence: globalSequence),
                Key: key,
                Series: series,
                Sequence: sequence,
                StartedTicks: Stopwatch.GetTimestamp(),
                Output: output,
                BeginRecorded: selected);

            if (selected)
            {
                RecordQueryBegin(
                    observation: observation,
                    deferred: false,
                    captureCaller: captureCaller);
            }
            else if (series is null && Interlocked.Increment(location: ref _untrackedQueries) == 1)
            {
                WriteRecord(
                    record: "phase=limit operation=QueryApiKeys",
                    details:
                    $"keyLimit={MaximumQueryKeys}; newKeySamplesSuppressed=True; failurePromotionBudget={MaximumAdditionalQueryFailures}");
            }

            return observation;
        }
        finally
        {
            errorState.Restore();
        }
    }

    internal void EndQuery(
        RuntimeBridgeQueryObservation observation,
        int result,
        int error,
        Func<string>? captureCaller = null)
    {
        var errorState = NativeErrorState.Capture();

        try
        {
            if (observation.Id <= 0)
            {
                return;
            }

            Interlocked.Increment(location: ref _completedCounts[(int)RuntimeBridgeOperation.QueryApi]);

            if (observation.Series is { } series)
            {
                Interlocked.Increment(location: ref series.Completed);
            }

            if (result < 0)
            {
                Interlocked.Increment(location: ref _queryFailures);

                if (observation.Series is { } failedSeries)
                {
                    Interlocked.Increment(location: ref failedSeries.Failures);
                }
            }

            if (!observation.BeginRecorded)
            {
                if (result >= 0 || !PromoteQueryFailure())
                {
                    return;
                }

                RecordQueryBegin(
                    observation: observation,
                    deferred: true,
                    captureCaller: captureCaller);
            }

            var returnedObject = "notRead";

            if (result >= 0)
            {
                returnedObject = RuntimeBridgeMemoryReader.TryReadPointer(
                    address: observation.Output,
                    value: out var value)
                    ? $"0x{value:X}"
                    : "unreadable";
            }

            Interlocked.Increment(location: ref _queryReportedCompletions);

            WriteRecord(
                record: $"phase=end operation=QueryApi id={observation.Id}",
                details:
                $"hresult=0x{unchecked((uint)result):X8}; succeeded={result >= 0}; win32Error={error}; returnedObject={returnedObject}");
        }
        finally
        {
            errorState.Restore();
        }
    }

    private RuntimeBridgeQuerySeries? FindQuerySeries(
        RuntimeBridgeQueryKey key)
    {
        // Expected O(1) lookup; the table retains at most 64 keys for the diagnostic session.
        lock (_queryGate)
        {
            if (_querySeries.TryGetValue(
                    key: key,
                    value: out var series))
            {
                return series;
            }

            if (_querySeries.Count >= MaximumQueryKeys)
            {
                return null;
            }

            series = new RuntimeBridgeQuerySeries();

            _querySeries.Add(
                key: key,
                value: series);

            return series;
        }
    }

    private static bool IsQuerySample(
        long sequence)
    {
        return sequence > 0 && (sequence <= 8 || (sequence & (sequence - 1)) == 0);
    }

    private bool PromoteQueryFailure()
    {
        var failure = Interlocked.Increment(location: ref _additionalQueryFailures);

        if (failure <= MaximumAdditionalQueryFailures)
        {
            return true;
        }

        if (failure == MaximumAdditionalQueryFailures + 1)
        {
            WriteRecord(
                record: "phase=limit operation=QueryApiFailures",
                details:
                $"additionalFailureLimit={MaximumAdditionalQueryFailures}; additionalFailurePairsSuppressed=True; perKeySamplingContinues=True; totalsContinue=True");
        }

        return false;
    }

    private void RecordQueryBegin(
        RuntimeBridgeQueryObservation observation,
        bool deferred,
        Func<string>? captureCaller)
    {
        Interlocked.Increment(location: ref _queryReportedCalls);

        if (observation.Series is { } series)
        {
            Interlocked.Increment(location: ref series.Reported);
        }

        WriteRecord(
            record: $"phase=begin operation=QueryApi id={observation.Id}",
            details: AppendCaller(
                details: $"{DescribeQueryKey(key: observation.Key)}; outputLocation=0x{observation.Output:X}; "
                + $"keyCount={observation.Sequence}; keyTracked={observation.Series is not null}; sampling=first8+power2; "
                + $"startedTicks={observation.StartedTicks}; deferredForFailure={deferred}; "
                + $"callerCapture={(deferred ? "afterResult" : "beforeTarget")}",
                captureCaller: captureCaller));
    }

    private void WriteQuerySummary(
        long started,
        long completed)
    {
        KeyValuePair<RuntimeBridgeQueryKey, RuntimeBridgeQuerySeries>[] series;

        lock (_queryGate)
        {
            series = _querySeries.ToArray();
        }

        var additionalFailures = Interlocked.Read(location: ref _additionalQueryFailures);
        var reportedCompletions = Interlocked.Read(location: ref _queryReportedCompletions);

        WriteRecord(
            record: "phase=summary operation=QueryApi",
            details:
            $"started={started} completed={completed} reportedCalls={Interlocked.Read(location: ref _queryReportedCalls)} "
            + $"suppressedCompletions={Math.Max(val1: 0, val2: completed - reportedCompletions)} failures={Interlocked.Read(location: ref _queryFailures)} "
            + $"trackedKeys={series.Length} keyLimit={MaximumQueryKeys} untrackedQueries={Interlocked.Read(location: ref _untrackedQueries)} "
            + $"additionalFailuresReported={Math.Min(val1: additionalFailures, val2: MaximumAdditionalQueryFailures)} "
            + $"additionalFailuresSuppressed={Math.Max(val1: 0, val2: additionalFailures - MaximumAdditionalQueryFailures)} "
            + $"additionalFailureLimit={MaximumAdditionalQueryFailures}");

        foreach (var entry in series)
        {
            WriteRecord(
                record: "phase=summary operation=QueryApiKey",
                details:
                $"{DescribeQueryKey(key: entry.Key)}; started={Interlocked.Read(location: ref entry.Value.Started)}; "
                + $"completed={Interlocked.Read(location: ref entry.Value.Completed)}; failures={Interlocked.Read(location: ref entry.Value.Failures)}; "
                + $"reportedCalls={Interlocked.Read(location: ref entry.Value.Reported)}");
        }
    }

    private static string DescribeQueryKey(
        RuntimeBridgeQueryKey key)
    {
        var provider = key.ProviderReadable
            ? key.Provider.ToString(format: "D")
            : "unreadable";

        var requestedInterface = key.InterfaceReadable
            ? key.RequestedInterface.ToString(format: "D")
            : "unreadable";

        return $"provider={provider}; interface={requestedInterface}";
    }
}
