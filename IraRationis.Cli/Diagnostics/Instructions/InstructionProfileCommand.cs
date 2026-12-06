// /*
//  * @file InstructionProfileCommand.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Cli\Diagnostics\Instructions\InstructionProfileCommand.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

/*
 * @file InstructionProfileCommand.cs
 * @description Summarizes sampled VEH counters and instruction locations after a title exits.
 * @author Damon William
 * @date 2026-12-04
 * @details Cumulative counters belong to a thread or opcode. Location columns identify sampled sites only.
 */

using System.Globalization;
using System.Text.RegularExpressions;

namespace IraRationis.Cli.Diagnostics.Instructions;

internal static partial class InstructionProfileCommand
{
    private const string CheckpointPrefix = "[performance] IRX-R28-VEH: kind=";

    private const int MaximumDistinctKeys = 65_536;

    internal static int Execute(
        string titleLog,
        string reportDirectory,
        TextWriter output)
    {
        var instructionCounts =
            new Dictionary<(ulong Thread, string Kind), ulong>();

        var siteSamples =
            new Dictionary<(ulong ImageBase, ulong Rva, string Kind), int>();

        var threadWork =
            new Dictionary<ulong, (ulong InstructionQueries, ulong DestinationQueries, ulong ZeroedLines)>();

        var unmatched = 0;

        foreach (var line in File.ReadLines(path: titleLog))
        {
            if (!line.StartsWith(
                    value: CheckpointPrefix,
                    comparisonType: StringComparison.Ordinal))
            {
                continue;
            }

            var match = CheckpointPattern()
                .Match(input: line);

            if (!match.Success)
            {
                unmatched++;

                continue;
            }

            var thread = ReadHex(
                match: match,
                field: "thread");

            var kind = match.Groups[groupname: "kind"].Value;
            var key = (thread, kind);

            instructionCounts[key: key] =
                Math.Max(
                    val1: instructionCounts.GetValueOrDefault(key: key),
                    val2: ReadHex(
                        match: match,
                        field: "handled"));

            var work = threadWork.GetValueOrDefault(key: thread);

            threadWork[key: thread] = (Math.Max(
                    val1: work.InstructionQueries,
                    val2: ReadHex(
                        match: match,
                        field: "instructionQueries")),
                Math.Max(
                    val1: work.DestinationQueries,
                    val2: ReadHex(
                        match: match,
                        field: "destinationQueries")),
                Math.Max(
                    val1: work.ZeroedLines,
                    val2: ReadHex(
                        match: match,
                        field: "zeroedLines")));

            if (match.Groups[groupname: "rva"].Success)
            {
                var rip = ReadHex(
                    match: match,
                    field: "rip");

                var rva = ReadHex(
                    match: match,
                    field: "rva");

                if (rva <= rip)
                {
                    var site = (rip - rva, rva, kind);

                    siteSamples[key: site] = siteSamples.GetValueOrDefault(key: site) + 1;
                }
            }

            if (instructionCounts.Count > MaximumDistinctKeys || siteSamples.Count > MaximumDistinctKeys)
            {
                throw new InvalidDataException(
                    message: "Instruction profile exceeds the distinct thread or site budget.");
            }
        }

        Directory.CreateDirectory(path: reportDirectory);

        using var counts = File.CreateText(
            path: Path.Combine(
                path1: reportDirectory,
                path2: "instruction-emulation.tsv"));

        counts.WriteLine(value: "threadId\tkind\thandledLowerBound");

        var handled = (UInt128)0;

        foreach ((var key, var count) in instructionCounts
                     .OrderByDescending(keySelector: static pair => pair.Value)
                     .ThenBy(keySelector: static pair => pair.Key.Thread)
                     .ThenBy(
                         keySelector: static pair => pair.Key.Kind,
                         comparer: StringComparer.Ordinal))
        {
            counts.WriteLine(value: FormattableString.Invariant(formattable: $"0x{key.Thread:X}\t{key.Kind}\t{count}"));

            handled += count;
        }

        using var sites = File.CreateText(
            path: Path.Combine(
                path1: reportDirectory,
                path2: "instruction-sites.tsv"));

        sites.WriteLine(value: "imageBase\trva\tkind\tcheckpointRecords");

        foreach ((var site, var samples) in siteSamples
                     .OrderByDescending(keySelector: static pair => pair.Value)
                     .ThenBy(keySelector: static pair => pair.Key.ImageBase)
                     .ThenBy(keySelector: static pair => pair.Key.Rva)
                     .ThenBy(
                         keySelector: static pair => pair.Key.Kind,
                         comparer: StringComparer.Ordinal))
        {
            sites.WriteLine(
                value: FormattableString.Invariant(
                    formattable: $"0x{site.ImageBase:X}\t0x{site.Rva:X}\t{site.Kind}\t{samples}"));
        }

        var instructionQueries = (UInt128)0;
        var destinationQueries = (UInt128)0;
        var zeroedLines = (UInt128)0;

        foreach (var work in threadWork.Values)
        {
            instructionQueries += work.InstructionQueries;
            destinationQueries += work.DestinationQueries;
            zeroedLines += work.ZeroedLines;
        }

        output.WriteLine(
            value: FormattableString.Invariant(
                formattable:
                $"[instruction-profile] reportingThreads={threadWork.Count}; reportedSites={siteSamples.Count}; malformedCheckpoints={unmatched}."));

        output.WriteLine(
            value: FormattableString.Invariant(
                formattable:
                $"[instruction-profile] sampled lower bounds: handled={handled}; instructionRegionQueries={instructionQueries}; destinationRegionQueries={destinationQueries}; zeroedLines={zeroedLines}."));

        return 0;
    }

    private static ulong ReadHex(
        Match match,
        string field)
    {
        return ulong.Parse(
            s: match.Groups[groupname: field].ValueSpan,
            style: NumberStyles.HexNumber,
            provider: CultureInfo.InvariantCulture);
    }

    [GeneratedRegex(
        pattern: "^"
        + @"\[performance\] IRX-R28-VEH: kind=(?<kind>[A-Z0-9_]{1,24}) tid=0x(?<thread>[0-9A-Fa-f]{1,16})"
        + @" handled=0x(?<handled>[0-9A-Fa-f]{1,16}) zeroedLines=0x(?<zeroedLines>[0-9A-Fa-f]{1,16})"
        + @" regionQueries=0x[0-9A-Fa-f]{1,16} instructionQueries=0x(?<instructionQueries>[0-9A-Fa-f]{1,16})"
        + @" destinationQueries=0x(?<destinationQueries>[0-9A-Fa-f]{1,16})"
        + @" (?:residentQueries|residentHits|batchRuns|batchedLines|adjacentBatchRuns)=0x[0-9A-Fa-f]{1,16}"
        + @"(?: (?:residentQueries|residentHits|batchRuns|batchedLines|adjacentBatchRuns)=0x[0-9A-Fa-f]{1,16}){0,4}"
        + @" rip=0x(?<rip>[0-9A-Fa-f]{1,16})(?: rva=0x(?<rva>[0-9A-Fa-f]{1,16}))?$",
        options: RegexOptions.CultureInvariant)]
    private static partial Regex CheckpointPattern();
}
