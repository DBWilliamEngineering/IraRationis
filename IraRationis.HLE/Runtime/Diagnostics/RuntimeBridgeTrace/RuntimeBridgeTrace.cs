// /*
//  * @file RuntimeBridgeTrace.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.HLE\Runtime\Diagnostics\RuntimeBridgeTrace\RuntimeBridgeTrace.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.Diagnostics;
using System.Runtime.InteropServices;
using IraRationis.HLE.Interop;
using IraRationis.HLE.Runtime.Diagnostics.Models;

namespace IraRationis.HLE.Runtime.Diagnostics.RuntimeBridgeTrace;

internal sealed partial class RuntimeBridgeTrace
{
    private const int MaximumWriterFailures = 3;

    private const int MaximumDetailCharacters = 2048;

    private static readonly int OperationCount = Enum.GetValues<RuntimeBridgeOperation>()
        .Length;

    private readonly long[] _completedCounts = new long[OperationCount];

    private readonly int _perOperationLimit;

    private readonly long[] _startedCounts = new long[OperationCount];

    private readonly TextWriter _writer;

    private readonly object _writerGate = new();

    private long _noteCount;

    private int _summaryWritten;

    private int _writerFailures;

    internal RuntimeBridgeTrace(
        TextWriter writer,
        int perOperationLimit = 128)
    {
        ArgumentNullException.ThrowIfNull(argument: writer);
        ArgumentOutOfRangeException.ThrowIfNegative(value: perOperationLimit);

        _writer = writer;
        _perOperationLimit = perOperationLimit;
    }

    internal long Begin(
        RuntimeBridgeOperation operation,
        string details)
    {
        return Begin(
            operation: operation,
            details: details,
            captureCaller: null);
    }

    internal long Begin(
        RuntimeBridgeOperation operation,
        string details,
        Func<string>? captureCaller)
    {
        var errorState = NativeErrorState.Capture();

        try
        {
            var operationIndex = (int)operation;

            if ((uint)operationIndex >= (uint)OperationCount)
            {
                return 0;
            }

            var sequence = Interlocked.Increment(location: ref _startedCounts[operationIndex]);

            var callId = CreateCallId(
                operationIndex: operationIndex,
                sequence: sequence);

            if (sequence <= _perOperationLimit)
            {
                WriteRecord(
                    record: $"phase=begin operation={operation} id={callId}",
                    details: AppendCaller(
                        details: details,
                        captureCaller: captureCaller));
            }
            else if (sequence == (long)_perOperationLimit + 1)
            {
                WriteRecord(
                    record: $"phase=limit operation={operation} id={callId}",
                    details:
                    $"limit={_perOperationLimit} subsequentBeginAndEndRecordsSuppressed=true totalsContinue=true");
            }

            return callId;
        }
        finally
        {
            errorState.Restore();
        }
    }

    internal void End(
        RuntimeBridgeOperation operation,
        long callId,
        string details)
    {
        var errorState = NativeErrorState.Capture();

        try
        {
            var operationIndex = (int)operation;

            if ((uint)operationIndex >= (uint)OperationCount
                || callId <= 0
                || (callId - 1) % OperationCount != operationIndex)
            {
                return;
            }

            Interlocked.Increment(location: ref _completedCounts[operationIndex]);

            if (GetOperationSequence(callId: callId) <= _perOperationLimit)
            {
                WriteRecord(
                    record: $"phase=end operation={operation} id={callId}",
                    details: details);
            }
        }
        finally
        {
            errorState.Restore();
        }
    }

    internal void Note(
        string details)
    {
        var errorState = NativeErrorState.Capture();

        try
        {
            var sequence = Interlocked.Increment(location: ref _noteCount);

            if (sequence <= _perOperationLimit)
            {
                WriteRecord(
                    record: "phase=note",
                    details: details);
            }
            else if (sequence == (long)_perOperationLimit + 1)
            {
                WriteRecord(
                    record: "phase=limit operation=Note",
                    details: $"limit={_perOperationLimit} subsequentRecordsSuppressed=true totalsContinue=true");
            }
        }
        finally
        {
            errorState.Restore();
        }
    }

    internal void WriteSummary()
    {
        var errorState = NativeErrorState.Capture();

        try
        {
            if (Interlocked.Exchange(
                    location1: ref _summaryWritten,
                    value: 1)
                != 0)
            {
                return;
            }

            for (var operationIndex = 0; operationIndex < OperationCount; operationIndex++)
            {
                var started = Interlocked.Read(location: ref _startedCounts[operationIndex]);
                var completed = Interlocked.Read(location: ref _completedCounts[operationIndex]);

                if ((RuntimeBridgeOperation)operationIndex == RuntimeBridgeOperation.QueryApi)
                {
                    WriteQuerySummary(
                        started: started,
                        completed: completed);

                    continue;
                }

                var suppressed = Math.Max(
                    val1: 0,
                    val2: started - _perOperationLimit);

                WriteRecord(
                    record: $"phase=summary operation={(RuntimeBridgeOperation)operationIndex}",
                    details:
                    $"started={started} completed={completed} callsBeyondLimit={suppressed} limit={_perOperationLimit}");
            }

            var notes = Interlocked.Read(location: ref _noteCount);

            WriteRecord(
                record: "phase=summary operation=Trace",
                details: $"notes={notes} notesBeyondLimit={Math.Max(val1: 0, val2: notes - _perOperationLimit)} "
                + $"writerFailures={Volatile.Read(location: ref _writerFailures)} writerFailureLimit={MaximumWriterFailures}");
        }
        finally
        {
            errorState.Restore();
        }
    }

    private static long CreateCallId(
        int operationIndex,
        long sequence)
    {
        return (sequence - 1) * OperationCount + operationIndex + 1;
    }

    private static string AppendCaller(
        string details,
        Func<string>? captureCaller)
    {
        if (captureCaller is null)
        {
            return details;
        }

        string caller;

        try
        {
            caller = captureCaller();
        }
        catch
        {
            caller = "unavailable";
        }

        return $"{details}; caller={caller}";
    }

    private static long GetOperationSequence(
        long callId)
    {
        return (callId - 1) / OperationCount + 1;
    }

    private void WriteRecord(
        string record,
        string details)
    {
        lock (_writerGate)
        {
            if (_writerFailures >= MaximumWriterFailures)
            {
                return;
            }

            try
            {
                var nativeThreadId = OperatingSystem.IsWindows()
                    ? GetCurrentThreadId()
                    : 0;

                var detailText = LimitDetails(details: details);

                _writer.WriteLine(
                    value: $"[runtime-bridge] utc={DateTime.UtcNow:O} ticks={Stopwatch.GetTimestamp()} "
                    + $"frequency={Stopwatch.Frequency} pid={Environment.ProcessId} nativeTid={nativeThreadId} "
                    + $"{record} {detailText}");
            }
            catch
            {
                _writerFailures++;
            }
        }
    }

    private static string LimitDetails(
        string details)
    {
        var boundedDetails = details.Length <= MaximumDetailCharacters
            ? details
            : string.Concat(
                str0: details.AsSpan(
                    start: 0,
                    length: MaximumDetailCharacters),
                str1: "...(truncated)");

        return boundedDetails
            .Replace(
                oldValue: "\r",
                newValue: "\\r")
            .Replace(
                oldValue: "\n",
                newValue: "\\n");
    }

    [LibraryImport(libraryName: "kernel32.dll")]
    private static partial uint GetCurrentThreadId();
}
