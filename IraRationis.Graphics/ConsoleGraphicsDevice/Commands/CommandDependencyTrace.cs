// /*
//  * @file CommandDependencyTrace.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Commands\CommandDependencyTrace.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

using System.Diagnostics;
using IraRationis.Graphics.Commands;
using IraRationis.Graphics.Commands.Models;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private const int CommandDependencyTraceCapacity = 1 << 17;

    private static readonly Lock CommandDependencyTraceGate = new();

    private static readonly CommandDependencyEntry[]? CommandDependencyHistory =
        Environment.GetEnvironmentVariable(variable: "IRX_TRACE_COMMAND_DEPENDENCIES") == "1"
            ? new CommandDependencyEntry[CommandDependencyTraceCapacity]
            : null;

    private static long _commandDependencySequence;

    private static void TraceCommandDependency(
        CommandDependencyEvent kind,
        nint queue,
        nint list,
        int segment,
        ulong address,
        ulong value,
        int bytes,
        uint flags)
    {
        if (CommandDependencyHistory is not { } history)
        {
            return;
        }

        lock (CommandDependencyTraceGate)
        {
            var sequence = ++_commandDependencySequence;

            history[(int)((sequence - 1) & (CommandDependencyTraceCapacity - 1))] =
                new CommandDependencyEntry(
                    Sequence: sequence,
                    Timestamp: Stopwatch.GetTimestamp(),
                    Event: kind,
                    Queue: queue,
                    List: list,
                    Segment: segment,
                    Thread: Environment.CurrentManagedThreadId,
                    Address: address,
                    Value: value,
                    Bytes: bytes,
                    Flags: flags);
        }
    }

    private static bool CommandDependencyOverlaps(
        ulong first,
        int firstBytes,
        ulong second,
        int secondBytes)
    {
        return firstBytes > 0
            && secondBytes > 0
            && (first <= second
                ? second - first < (ulong)firstBytes
                : first - second < (ulong)secondBytes);
    }

    private static void ReportCommandDependencyFailure(
        MemoryWait wait,
        nint queue,
        nint list,
        int segment,
        ulong value,
        RecordedCommandState? recordingState = null)
    {
        Console.Error.WriteLine(
            value: $"[graphics] IRX-COMMAND-WAIT: queue=0x{queue:X}; list=0x{list:X}; segment={segment}; "
            + $"address=0x{wait.Address:X}; bytes={wait.Bytes}; comparison={wait.Comparison}; reference=0x{wait.Reference:X}; current=0x{value:X}.");

        ReportAsyncQueueState();

        // Explicit future scalar writes on the blocked recording cannot execute until
        // this wait succeeds. Do not inspect a newly reset guest object's state.
        var laterWrites = 0;

        if (list != 0
            && segment >= 0
            && (recordingState ?? CommandStates.GetValueOrDefault(key: list))
            is { } state)
        {
            for (var index = segment + 1; index < state.MemoryBoundaries.Count; index++)
            {
                if (state.MemoryBoundaries[index: index].Write is not { } write
                    || !CommandDependencyOverlaps(
                        first: wait.Address,
                        firstBytes: wait.Bytes,
                        second: write.Address,
                        secondBytes: write.Bytes))
                {
                    continue;
                }

                laterWrites++;

                if (laterWrites <= 16)
                {
                    Console.Error.WriteLine(
                        value: $"[graphics] IRX-COMMAND-WAIT future same-list write: segment={index}; "
                        + $"address=0x{write.Address:X}; bytes={write.Bytes}; value=0x{write.Value:X}; flags={write.Flags}.");
                }
            }
        }

        Console.Error.WriteLine(
            value: $"[graphics] IRX-COMMAND-WAIT future same-list overlapping writes={laterWrites}.");

        if (CommandDependencyHistory is not { } history)
        {
            Console.Error.WriteLine(
                value: "[graphics] IRX-COMMAND-WAIT history disabled; set IRX_TRACE_COMMAND_DEPENDENCIES=1.");

            return;
        }

        Span<CommandDependencyEntry> matches = stackalloc CommandDependencyEntry[64];
        Span<CommandDependencyEntry> lifecycle = stackalloc CommandDependencyEntry[64];

        var relatedLists = new HashSet<nint>();

        var lifecycleCopied = 0;
        var lifecycleMatched = 0;
        var copied = 0;
        var matched = 0;

        long total;

        lock (CommandDependencyTraceGate)
        {
            total = _commandDependencySequence;

            var oldest = Math.Max(
                val1: 1L,
                val2: total - history.Length + 1);

            for (var sequence = total; sequence >= oldest; sequence--)
            {
                var entry =
                    history[(int)((sequence - 1) & (CommandDependencyTraceCapacity - 1))];

                if (entry.Sequence != sequence
                    || !CommandDependencyOverlaps(
                        first: wait.Address,
                        firstBytes: wait.Bytes,
                        second: entry.Address,
                        secondBytes: entry.Bytes))
                {
                    continue;
                }

                matched++;

                if (copied >= matches.Length)
                {
                    continue;
                }

                matches[index: copied++] = entry;

                if (entry.List != 0)
                {
                    _ = relatedLists.Add(item: entry.List);
                }
            }

            if (list != 0)
            {
                _ = relatedLists.Add(item: list);
            }

            // Pointer identities can be reused; sequence order is evidence, not
            // a generation proof. This bounded second scan runs only on failure.
            for (var sequence = total; sequence >= oldest; sequence--)
            {
                var entry = history[(int)((sequence - 1) & (CommandDependencyTraceCapacity - 1))];

                if (entry.Sequence != sequence
                    || entry.Event is not (CommandDependencyEvent.ListAdmitted
                        or CommandDependencyEvent.ListBatchStarted
                        or CommandDependencyEvent.ListRetired)
                    || !relatedLists.Contains(item: entry.List))
                {
                    continue;
                }

                lifecycleMatched++;

                if (lifecycleCopied < lifecycle.Length)
                {
                    lifecycle[index: lifecycleCopied++] = entry;
                }
            }
        }

        Console.Error.WriteLine(
            value:
            $"[graphics] IRX-COMMAND-WAIT recorded events={total}; retained={Math.Min(val1: total, val2: history.Length)}; "
            + $"overlapMatches={matched}; printed={copied}; ringWrapped={total > history.Length}.");

        for (var index = copied - 1; index >= 0; index--)
        {
            var entry = matches[index: index];

            Console.Error.WriteLine(
                value: $"[graphics] IRX-COMMAND-DEPENDENCY seq={entry.Sequence}; event={entry.Event}; "
                + $"qpc={entry.Timestamp}; thread={entry.Thread}; queue=0x{entry.Queue:X}; list=0x{entry.List:X}; "
                + $"segment={entry.Segment}; address=0x{entry.Address:X}; bytes={entry.Bytes}; value=0x{entry.Value:X}; flags={entry.Flags}.");
        }

        Console.Error.WriteLine(
            value:
            $"[graphics] IRX-COMMAND-LIFECYCLE relatedLists={relatedLists.Count}; matches={lifecycleMatched}; printed={lifecycleCopied}.");

        for (var index = lifecycleCopied - 1; index >= 0; index--)
        {
            var entry = lifecycle[index: index];

            Console.Error.WriteLine(
                value: $"[graphics] IRX-COMMAND-LIFECYCLE seq={entry.Sequence}; event={entry.Event}; "
                + $"qpc={entry.Timestamp}; thread={entry.Thread}; hostQueue=0x{entry.Queue:X}; list=0x{entry.List:X}.");
        }
    }

    private enum CommandDependencyEvent : byte
    {
        WriteRecorded,

        WaitRecorded,

        WriteEntered,

        WritePublished,

        WaitEntered,

        WaitSatisfied,

        ListAdmitted,

        ListBatchStarted,

        ListRetired
    }

    private readonly record struct CommandDependencyEntry(
        long Sequence,
        long Timestamp,
        CommandDependencyEvent Event,
        nint Queue,
        nint List,
        int Segment,
        int Thread,
        ulong Address,
        ulong Value,
        int Bytes,
        uint Flags);
}
