// /*
//  * @file InputDiagnosticReportTests.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Runtime.Tests\Input\InputDiagnosticReportTests.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using IraRationis.HLE.Input.Diagnostics;
using IraRationis.HLE.Input.Diagnostics.Models;

namespace IraRationis.Runtime.Tests.Input;

internal static class InputDiagnosticReportTests
{
    internal static void Run()
    {
        DisabledReportsDoNotFormat();
        FrequentReadsPreserveRareEvents();
        ConcurrentReportsStayBounded();
        ReportsCarryClockAndThreadEvidence();
        DiagnosticsPreserveErrorState();

        Console.WriteLine(value: "Bounded input diagnostic correlation contracts passed.");
    }

    private static void DisabledReportsDoNotFormat()
    {
        var formatted = false;
        var written = false;

        var report = new InputDiagnosticReport(
            enabled: false,
            writeLine: _ => written = true);

        report.Write(
            category: InputDiagnosticCategory.GuestReading,
            state: 0,
            describe: _ =>
            {
                formatted = true;

                return "unexpected";
            });

        Require(
            condition: !formatted && !written,
            message: "Disabled input tracing must neither format nor emit a record.");
    }

    private static void FrequentReadsPreserveRareEvents()
    {
        var records = new List<string>();

        var report = new InputDiagnosticReport(
            enabled: true,
            writeLine: records.Add);

        var formatted = 0;

        for (var observation = 1; observation <= 4096; observation++)
        {
            report.Write(
                category: InputDiagnosticCategory.CurrentReading,
                state: observation,
                describe: value =>
                {
                    formatted++;

                    return $"reading={value}";
                });
        }

        Require(
            condition: records.Count <= 24 && records.Count == formatted,
            message: "Frequent reads must have a bounded output budget, and suppressed reads must not be formatted.");

        Require(
            condition: records[^1]
                .Contains(
                    value: "count=4096;",
                    comparisonType: StringComparison.Ordinal)
            && records[^1]
                .Contains(
                    value: "suppressedTotal=4079;",
                    comparisonType: StringComparison.Ordinal),
            message: "A later input sample must disclose how many earlier observations sampling omitted.");

        report.Write(
            category: InputDiagnosticCategory.FindDeviceFailure,
            state: 0,
            describe: static _ => "result=0x838A0002");

        report.Write(
            category: InputDiagnosticCategory.GuestYPressed,
            state: 0,
            describe: static _ => "Y=True");

        report.Write(
            category: InputDiagnosticCategory.GuestYReleased,
            state: 0,
            describe: static _ => "Y=False");

        report.Write(
            category: InputDiagnosticCategory.GuestAPressed,
            state: 0,
            describe: static _ => "A=True");

        report.Write(
            category: InputDiagnosticCategory.GuestAReleased,
            state: 0,
            describe: static _ => "A=False");

        Require(
            condition: records[^5]
                .Contains(
                    value: "event=FindDeviceFailure;",
                    comparisonType: StringComparison.Ordinal)
            && records[^4]
                .Contains(
                    value: "event=GuestYPressed;",
                    comparisonType: StringComparison.Ordinal)
            && records[^3]
                .Contains(
                    value: "event=GuestYReleased;",
                    comparisonType: StringComparison.Ordinal)
            && records[^2]
                .Contains(
                    value: "event=GuestAPressed;",
                    comparisonType: StringComparison.Ordinal)
            && records[^1]
                .Contains(
                    value: "event=GuestAReleased;",
                    comparisonType: StringComparison.Ordinal),
            message: "Frequent polling must leave each button edge and lookup failure its own report budget.");
    }

    private static void ConcurrentReportsStayBounded()
    {
        var writes = 0;

        var report = new InputDiagnosticReport(
            enabled: true,
            writeLine: _ => Interlocked.Increment(location: ref writes));

        Parallel.For(
            fromInclusive: 0,
            toExclusive: 8192,
            body: observation =>
                report.Write(
                    category: InputDiagnosticCategory.DeviceCallbackEnter,
                    state: observation,
                    describe: static value => $"delivery={value}"));

        Require(
            condition: writes is > 0 and <= 24,
            message: "Concurrent callback delivery must retain a shared, bounded diagnostic budget.");
    }

    private static void ReportsCarryClockAndThreadEvidence()
    {
        string? record = null;

        var report = new InputDiagnosticReport(
            enabled: true,
            writeLine: value => record = value);

        var earliestUtc = DateTimeOffset.UtcNow;
        var earliestTimestamp = Stopwatch.GetTimestamp();

        report.Write(
            category: InputDiagnosticCategory.DeviceRegistration,
            state: 42UL,
            describe: static token => $"token={token}");

        var latestTimestamp = Stopwatch.GetTimestamp();
        var latestUtc = DateTimeOffset.UtcNow;

        Require(
            condition: record is not null,
            message: "The first enabled diagnostic record must be emitted.");

        var fields = record!
            .Split(separator: "; ")
            .Select(
                selector: field => field.Split(
                    separator: '=',
                    count: 2))
            .Where(predicate: parts => parts.Length == 2)
            .ToDictionary(
                keySelector: parts => parts[0],
                elementSelector: parts => parts[1],
                comparer: StringComparer.Ordinal);

        var utc = DateTimeOffset.Parse(
            input: fields[key: "utc"],
            formatProvider: CultureInfo.InvariantCulture);

        var timestamp = long.Parse(
            s: fields[key: "qpc"],
            provider: CultureInfo.InvariantCulture);

        Require(
            condition: utc >= earliestUtc
            && utc <= latestUtc
            && timestamp >= earliestTimestamp
            && timestamp <= latestTimestamp,
            message: "Input diagnostics must carry current UTC and monotonic timestamps for cross-log correlation.");

        Require(
            condition: long.Parse(
                s: fields[key: "qpcFrequency"],
                provider: CultureInfo.InvariantCulture)
            == Stopwatch.Frequency
            && int.Parse(
                s: fields[key: "process"],
                provider: CultureInfo.InvariantCulture)
            == Environment.ProcessId
            && uint.Parse(
                s: fields[key: "thread"],
                provider: CultureInfo.InvariantCulture)
            == InputDiagnosticNativeMethods.GetCurrentThreadId(),
            message: "Input diagnostic timestamps must identify their frequency, process, and native thread.");
    }

    private static void DiagnosticsPreserveErrorState()
    {
        var originalSystemError = Marshal.GetLastSystemError();
        var originalInvocationError = Marshal.GetLastPInvokeError();

        try
        {
            var report = new InputDiagnosticReport(
                enabled: true,
                writeLine: _ =>
                {
                    Marshal.SetLastPInvokeError(error: 333);
                    Marshal.SetLastSystemError(error: 444);

                    throw new IOException(message: "Authored diagnostic sink failure.");
                });

            Marshal.SetLastPInvokeError(error: 111);
            Marshal.SetLastSystemError(error: 222);

            report.Write(
                category: InputDiagnosticCategory.DeviceCallbackEnter,
                state: 1,
                describe: static _ => "delivery=authored");

            var systemError = Marshal.GetLastSystemError();
            var invocationError = Marshal.GetLastPInvokeError();

            Require(
                condition: systemError == 222 && invocationError == 111,
                message:
                "A failing diagnostic sink must preserve both native and managed error state without escaping.");

            Marshal.SetLastPInvokeError(error: 555);
            Marshal.SetLastSystemError(error: 666);

            report.Write(
                category: InputDiagnosticCategory.DeviceCallbackReturn,
                state: 1,
                describe: static _ => throw new IOException(message: "Authored diagnostic formatting failure."));

            systemError = Marshal.GetLastSystemError();
            invocationError = Marshal.GetLastPInvokeError();

            Require(
                condition: systemError == 666 && invocationError == 555,
                message:
                "A failing diagnostic formatter must preserve both native and managed error state without escaping.");
        }
        finally
        {
            Marshal.SetLastPInvokeError(error: originalInvocationError);
            Marshal.SetLastSystemError(error: originalSystemError);
        }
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
