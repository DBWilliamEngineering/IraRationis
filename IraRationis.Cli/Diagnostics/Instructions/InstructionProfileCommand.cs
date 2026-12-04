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

    internal static int Execute(string titleLog, string reportDirectory, TextWriter output)
    {
        var instructionCounts =
            new Dictionary<(ulong Thread, string Kind), ulong>();

        var siteSamples =
            new Dictionary<(ulong ImageBase, ulong Rva, string Kind), int>();

        var threadWork =
            new Dictionary<ulong, (ulong InstructionQueries, ulong DestinationQueries, ulong ZeroedLines)>();

        var unmatched = 0;

        foreach (var line in File.ReadLines(titleLog))
        {
            if (!line.StartsWith(CheckpointPrefix, StringComparison.Ordinal))
            {
                continue;
            }

            var match = CheckpointPattern().Match(line);

            if (!match.Success)
            {
                unmatched++;
                continue;
            }

            var thread = ReadHex(match, "thread");
            var kind = match.Groups["kind"].Value;
            var key = (thread, kind);

            instructionCounts[key] =
                Math.Max(instructionCounts.GetValueOrDefault(key), ReadHex(match, "handled"));

            var work = threadWork.GetValueOrDefault(thread);

            threadWork[thread] = (Math.Max(work.InstructionQueries, ReadHex(match, "instructionQueries")),
                Math.Max(work.DestinationQueries, ReadHex(match, "destinationQueries")),
                Math.Max(work.ZeroedLines, ReadHex(match, "zeroedLines")));

            if (match.Groups["rva"].Success)
            {
                var rip = ReadHex(match, "rip");
                var rva = ReadHex(match, "rva");

                if (rva <= rip)
                {
                    var site = (rip - rva, rva, kind);

                    siteSamples[site] = siteSamples.GetValueOrDefault(site) + 1;
                }
            }

            if (instructionCounts.Count > MaximumDistinctKeys || siteSamples.Count > MaximumDistinctKeys)
            {
                throw new InvalidDataException("Instruction profile exceeds the distinct thread or site budget.");
            }
        }

        Directory.CreateDirectory(reportDirectory);

        using var counts = File.CreateText(Path.Combine(reportDirectory, "instruction-emulation.tsv"));

        counts.WriteLine("threadId\tkind\thandledLowerBound");

        var handled = (UInt128)0;

        foreach (var (key, count) in instructionCounts.OrderByDescending(static pair => pair.Value)
                     .ThenBy(static pair => pair.Key.Thread).ThenBy(static pair => pair.Key.Kind, StringComparer.Ordinal))
        {
            counts.WriteLine(FormattableString.Invariant($"0x{key.Thread:X}\t{key.Kind}\t{count}"));

            handled += count;
        }

        using var sites = File.CreateText(Path.Combine(reportDirectory, "instruction-sites.tsv"));

        sites.WriteLine("imageBase\trva\tkind\tcheckpointRecords");

        foreach (var (site, samples) in siteSamples.OrderByDescending(static pair => pair.Value)
                     .ThenBy(static pair => pair.Key.ImageBase).ThenBy(static pair => pair.Key.Rva)
                     .ThenBy(static pair => pair.Key.Kind, StringComparer.Ordinal))
        {
            sites.WriteLine(FormattableString.Invariant($"0x{site.ImageBase:X}\t0x{site.Rva:X}\t{site.Kind}\t{samples}"));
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

        output.WriteLine(FormattableString.Invariant(
            $"[instruction-profile] reportingThreads={threadWork.Count}; reportedSites={siteSamples.Count}; malformedCheckpoints={unmatched}."));

        output.WriteLine(FormattableString.Invariant(
            $"[instruction-profile] sampled lower bounds: handled={handled}; instructionRegionQueries={instructionQueries}; destinationRegionQueries={destinationQueries}; zeroedLines={zeroedLines}."));

        return 0;
    }

    private static ulong ReadHex(Match match, string field)
    {
        return ulong.Parse(match.Groups[field].ValueSpan, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
    }

    [GeneratedRegex("^" + @"\[performance\] IRX-R28-VEH: kind=(?<kind>[A-Z0-9_]{1,24}) tid=0x(?<thread>[0-9A-Fa-f]{1,16})" +
                    @" handled=0x(?<handled>[0-9A-Fa-f]{1,16}) zeroedLines=0x(?<zeroedLines>[0-9A-Fa-f]{1,16})" +
                    @" regionQueries=0x[0-9A-Fa-f]{1,16} instructionQueries=0x(?<instructionQueries>[0-9A-Fa-f]{1,16})" +
                    @" destinationQueries=0x(?<destinationQueries>[0-9A-Fa-f]{1,16})" +
                    @" (?:residentQueries|residentHits|batchRuns|batchedLines|adjacentBatchRuns)=0x[0-9A-Fa-f]{1,16}" +
                    @"(?: (?:residentQueries|residentHits|batchRuns|batchedLines|adjacentBatchRuns)=0x[0-9A-Fa-f]{1,16}){0,4}" +
                    @" rip=0x(?<rip>[0-9A-Fa-f]{1,16})(?: rva=0x(?<rva>[0-9A-Fa-f]{1,16}))?$",
        RegexOptions.CultureInvariant)]

    private static partial Regex CheckpointPattern();
}
