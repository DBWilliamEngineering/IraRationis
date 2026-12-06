// /*
//  * @file RuntimeBridgeQueryTraceTests.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Runtime.Tests\RuntimeBridge\RuntimeBridgeQueryTraceTests.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.Globalization;
using System.Runtime.InteropServices;
using IraRationis.HLE.Interop;
using IraRationis.HLE.Runtime.Diagnostics.Models;
using IraRationis.HLE.Runtime.Diagnostics.RuntimeBridgeTrace;

namespace IraRationis.Runtime.Tests.RuntimeBridge;

internal static class RuntimeBridgeQueryTraceTests
{
    private const int Failure = unchecked((int)0x80004005);

    internal static void Run()
    {
        StartupPollingCannotHideAnotherInterface();
        UnsampledFailuresRetainTheirBeginAndEnd();
        KeyAndAdditionalFailureBudgetsStayBounded();
        ConcurrentQueriesRetainMatchingRecords();
        DiagnosticFailuresPreserveErrorState();

        Console.WriteLine(
            value: "Per-interface runtime query sampling, failure visibility, and correlation contracts passed.");
    }

    private static void StartupPollingCannotHideAnotherInterface()
    {
        using var writer = new StringWriter();

        var trace = new RuntimeBridgeTrace(
            writer: writer,
            perOperationLimit: 2);

        var frequentInterface = CreateKey(interfaceNumber: 1);
        var rareInterface = CreateKey(interfaceNumber: 2);
        var callerCaptures = 0;

        Func<string> captureCaller = () =>
        {
            callerCaptures++;

            return "authored+0x1234";
        };

        for (var queryIndex = 0; queryIndex < 4096; queryIndex++)
        {
            CompleteQuery(
                trace: trace,
                key: frequentInterface,
                result: 0,
                captureCaller: captureCaller);
        }

        var frequentRecordCount = Records(writer: writer)
            .Length;

        Require(
            condition: frequentRecordCount <= 48 && callerCaptures <= 24,
            message: "Repeated startup polling must bound records and stack capture independently of call volume.");

        var rareCall = CompleteQuery(
            trace: trace,
            key: rareInterface,
            result: Failure,
            captureCaller: captureCaller);

        trace.WriteSummary();
        var records = Records(writer: writer);

        Require(
            condition: records.Any(
                predicate: record => IsCall(
                        record: record,
                        phase: "begin",
                        callId: rareCall.Id)
                    && record.Contains(
                        value: $"interface={rareInterface.RequestedInterface:D}",
                        comparisonType: StringComparison.Ordinal))
            && records.Any(
                predicate: record => IsCall(
                        record: record,
                        phase: "end",
                        callId: rareCall.Id)
                    && record.Contains(
                        value: "hresult=0x80004005",
                        comparisonType: StringComparison.Ordinal)),
            message:
            "A failed request for a new interface must remain visible after another interface exhausts startup sampling.");

        Require(
            condition: records.Any(
                predicate: record => record.Contains(
                        value: "phase=summary operation=QueryApi ",
                        comparisonType: StringComparison.Ordinal)
                    && record.Contains(
                        value: "started=4097 completed=4097",
                        comparisonType: StringComparison.Ordinal)
                    && record.Contains(
                        value: "failures=1 trackedKeys=2",
                        comparisonType: StringComparison.Ordinal)),
            message: "Per-interface sampling must retain aggregate call, completion, and failure counts.");

        RequireMatchingPairs(records: records);
    }

    private static void UnsampledFailuresRetainTheirBeginAndEnd()
    {
        using var writer = new StringWriter();
        var trace = new RuntimeBridgeTrace(writer: writer);
        var key = CreateKey(interfaceNumber: 3);
        var captures = 0;

        Func<string> captureCaller = () =>
        {
            captures++;

            return "authored+0x5678";
        };

        for (var queryIndex = 0; queryIndex < 8; queryIndex++)
        {
            CompleteQuery(
                trace: trace,
                key: key,
                result: 0,
                captureCaller: captureCaller);
        }

        var failure = trace.BeginQuery(
            key: key,
            output: 0,
            captureCaller: captureCaller);

        Require(
            condition: !failure.BeginRecorded && captures == 8,
            message: "An unsampled query must defer expensive caller capture until an outcome requires a record.");

        trace.EndQuery(
            observation: failure,
            result: Failure,
            error: 0,
            captureCaller: captureCaller);

        var records = Records(writer: writer);

        Require(
            condition: captures == 9
            && records.Any(
                predicate: record => IsCall(
                        record: record,
                        phase: "begin",
                        callId: failure.Id)
                    && record.Contains(
                        value: "deferredForFailure=True",
                        comparisonType: StringComparison.Ordinal)
                    && record.Contains(
                        value: "callerCapture=afterResult",
                        comparisonType: StringComparison.Ordinal))
            && records.Any(
                predicate: record => IsCall(
                        record: record,
                        phase: "end",
                        callId: failure.Id)
                    && record.Contains(
                        value: "hresult=0x80004005",
                        comparisonType: StringComparison.Ordinal)),
            message: "An otherwise hidden failure must emit a clearly deferred begin and matching outcome.");

        var recordsBeforeSuppressedSuccess = records.Length;

        CompleteQuery(
            trace: trace,
            key: key,
            result: 0,
            captureCaller: captureCaller);

        Require(
            condition: Records(writer: writer)
                .Length
            == recordsBeforeSuppressedSuccess
            && captures == 9,
            message: "A suppressed successful query must not format records or capture its caller.");

        RequireMatchingPairs(records: Records(writer: writer));
    }

    private static void KeyAndAdditionalFailureBudgetsStayBounded()
    {
        using var writer = new StringWriter();
        var trace = new RuntimeBridgeTrace(writer: writer);

        for (var keyIndex = 0; keyIndex < RuntimeBridgeTrace.MaximumQueryKeys; keyIndex++)
        {
            CompleteQuery(
                trace: trace,
                key: CreateKey(interfaceNumber: keyIndex + 10),
                result: 0);
        }

        var overflowKey = CreateKey(interfaceNumber: 1000);

        CompleteQuery(
            trace: trace,
            key: overflowKey,
            result: 0);

        for (var failureIndex = 0; failureIndex < RuntimeBridgeTrace.MaximumAdditionalQueryFailures + 8; failureIndex++)
        {
            CompleteQuery(
                trace: trace,
                key: overflowKey,
                result: Failure);
        }

        trace.WriteSummary();
        var records = Records(writer: writer);

        var promotedFailures =
            records.Count(
                predicate: record => record.Contains(
                    value: "deferredForFailure=True",
                    comparisonType: StringComparison.Ordinal));

        Require(
            condition: promotedFailures == RuntimeBridgeTrace.MaximumAdditionalQueryFailures
            && records.Count(
                predicate: record =>
                    record.Contains(
                        value: "phase=limit operation=QueryApiKeys ",
                        comparisonType: StringComparison.Ordinal))
            == 1
            && records.Count(
                predicate: record =>
                    record.Contains(
                        value: "phase=limit operation=QueryApiFailures ",
                        comparisonType: StringComparison.Ordinal))
            == 1,
            message:
            "Untracked key failures must retain bounded visibility and disclose both exhausted diagnostic budgets once.");

        Require(
            condition: records.Count(
                predicate: record =>
                    record.Contains(
                        value: "phase=summary operation=QueryApiKey ",
                        comparisonType: StringComparison.Ordinal))
            == RuntimeBridgeTrace.MaximumQueryKeys
            && records.Any(
                predicate: record => record.Contains(
                        value: "phase=summary operation=QueryApi ",
                        comparisonType: StringComparison.Ordinal)
                    && record.Contains(
                        value: "additionalFailuresSuppressed=8",
                        comparisonType: StringComparison.Ordinal)),
            message:
            "New query keys must not grow retained state beyond its capacity, while omitted failures remain counted.");

        RequireMatchingPairs(records: records);
    }

    private static void ConcurrentQueriesRetainMatchingRecords()
    {
        using var writer = new StringWriter();
        var trace = new RuntimeBridgeTrace(writer: writer);

        Parallel.For(
            fromInclusive: 0,
            toExclusive: 512,
            body: queryIndex =>
                CompleteQuery(
                    trace: trace,
                    key: CreateKey(interfaceNumber: queryIndex % 4 + 2000),
                    result: queryIndex % 17 == 0
                        ? Failure
                        : 0));

        trace.WriteSummary();
        var records = Records(writer: writer);

        Require(
            condition: records.Any(
                predicate: record => record.Contains(
                        value: "phase=summary operation=QueryApi ",
                        comparisonType: StringComparison.Ordinal)
                    && record.Contains(
                        value: "started=512 completed=512",
                        comparisonType: StringComparison.Ordinal)
                    && record.Contains(
                        value: "trackedKeys=4",
                        comparisonType: StringComparison.Ordinal)),
            message: "Concurrent queries must retain exact aggregate counts and share a bounded key table.");

        RequireMatchingPairs(records: records);
    }

    private static void DiagnosticFailuresPreserveErrorState()
    {
        var originalErrors = NativeErrorState.Capture();

        try
        {
            using var writer = new DisruptiveRuntimeBridgeWriter(throwOnWrite: true);
            var trace = new RuntimeBridgeTrace(writer: writer);
            var key = CreateKey(interfaceNumber: 3000);
            Marshal.SetLastPInvokeError(error: 111);
            Marshal.SetLastSystemError(error: 222);

            var query = trace.BeginQuery(
                key: key,
                output: 0,
                captureCaller: static () => throw new IOException(message: "Authored caller failure."));

            var afterBegin = NativeErrorState.Capture();

            trace.EndQuery(
                observation: query,
                result: Failure,
                error: 0);

            var afterEnd = NativeErrorState.Capture();

            Require(
                condition: afterBegin.PInvokeError == 111
                && afterBegin.SystemError == 222
                && afterEnd.PInvokeError == 111
                && afterEnd.SystemError == 222,
                message:
                "Query diagnostics must contain caller/writer failures and preserve both native error states.");
        }
        finally
        {
            originalErrors.Restore();
        }
    }

    private static RuntimeBridgeQueryObservation CompleteQuery(
        RuntimeBridgeTrace trace,
        RuntimeBridgeQueryKey key,
        int result,
        Func<string>? captureCaller = null)
    {
        var observation = trace.BeginQuery(
            key: key,
            output: 0,
            captureCaller: captureCaller);

        trace.EndQuery(
            observation: observation,
            result: result,
            error: 0,
            captureCaller: captureCaller);

        return observation;
    }

    private static RuntimeBridgeQueryKey CreateKey(
        int interfaceNumber)
    {
        return new RuntimeBridgeQueryKey(
            Provider: Guid.Empty,
            RequestedInterface: new Guid(
                a: interfaceNumber,
                b: 0,
                c: 0,
                d: new byte[8]));
    }

    private static string[] Records(
        StringWriter writer)
    {
        return writer
            .ToString()
            .Split(
                separator: Environment.NewLine,
                options: StringSplitOptions.RemoveEmptyEntries);
    }

    private static void RequireMatchingPairs(
        string[] records)
    {
        var beginnings = records
            .Where(
                predicate: record => record.Contains(
                    value: "phase=begin operation=QueryApi ",
                    comparisonType: StringComparison.Ordinal))
            .Select(selector: CallId)
            .ToArray();

        var endings = records
            .Where(
                predicate: record => record.Contains(
                    value: "phase=end operation=QueryApi ",
                    comparisonType: StringComparison.Ordinal))
            .Select(selector: CallId)
            .ToArray();

        Require(
            condition: beginnings.Length
            == beginnings
                .Distinct()
                .Count()
            && endings.Length
            == endings
                .Distinct()
                .Count()
            && beginnings
                .Order()
                .SequenceEqual(second: endings.Order()),
            message:
            "Every emitted query outcome must match one unique begin record, including concurrent and promoted failures.");
    }

    private static bool IsCall(
        string record,
        string phase,
        long callId)
    {
        return record.Contains(
            value: $"phase={phase} operation=QueryApi id={callId} ",
            comparisonType: StringComparison.Ordinal);
    }

    private static long CallId(
        string record)
    {
        var start = record.IndexOf(
                value: " id=",
                comparisonType: StringComparison.Ordinal)
            + 4;

        var end = record.IndexOf(
            value: ' ',
            startIndex: start);

        return long.Parse(
            s: record.AsSpan(
                start: start,
                length: end - start),
            provider: CultureInfo.InvariantCulture);
    }

    private static void Require(
        bool condition,
        string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message: message);
        }
    }
}
