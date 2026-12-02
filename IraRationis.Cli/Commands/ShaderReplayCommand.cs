// SPDX-License-Identifier: GPL-3.0-or-later

using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using IraRationis.Game.Archives;
using IraRationis.Shaders.Containers;
using IraRationis.Shaders.Native;

namespace IraRationis.Cli.Commands;

internal static class ShaderReplayCommand
{
    private const int MaximumRows = 100000;
    private const int MaximumRefusals = 4096;
    private const int MaximumContainerBytes = 64 * 1024 * 1024;
    private const int MaximumManifestBytes = 64 * 1024 * 1024;

    internal static int Execute(string[] args, TextWriter output)
    {
        if (args.Length != 3)
        {
            output.WriteLine("Usage: irx shader-replay <shaders.rpf> <programs.tsv> <report.tsv>");

            return 2;
        }

        var archivePath = Path.GetFullPath(args[0]);
        var manifestPath = Path.GetFullPath(args[1]);
        var reportPath = Path.GetFullPath(args[2]);

        if (reportPath.Equals(archivePath, StringComparison.OrdinalIgnoreCase) ||
            reportPath.Equals(manifestPath, StringComparison.OrdinalIgnoreCase) ||
            new FileInfo(manifestPath).Length > MaximumManifestBytes)
        {
            throw new InvalidDataException("Invalid replay input or output path.");
        }

        using var archive = File.OpenRead(archivePath);
        using var manifest = new StreamReader(manifestPath);
        var header = manifest.ReadLine()?.Split('\t') ?? throw new InvalidDataException("Missing census header.");

        int Column(string name)
        {
            var index = Array.IndexOf(header, name);

            return index >= 0 ? index : throw new InvalidDataException($"Missing census column {name}.");
        }

        var offsetColumn = Column("recordOffset");
        var indexColumn = Column("programIndex");
        var containerColumn = Column("containerSha256");
        var nativeColumn = Column("nativeSha256");
        var statusColumn = Column("status");
        var stageColumn = Column("stage");
        var detailColumn = Column("detail");
        using var report = new StreamWriter(reportPath, false);
        report.WriteLine(
            "containerSha256\tnativeSha256\tstage\trecordOffset\tprogramIndex\tpriorStatus\tnewStatus\tpriorOffset\twindowStart\twindowWords\tdetail");
        var rows = 0;
        var refusals = 0;
        var resolved = 0;
        var mismatches = 0;

        while (manifest.ReadLine() is { } line)
        {
            if (++rows > MaximumRows)
            {
                throw new InvalidDataException("Census row budget exceeded.");
            }

            var fields = line.Split('\t');

            if (fields.Length != header.Length)
            {
                throw new InvalidDataException($"Malformed census row {rows}.");
            }

            if (fields[statusColumn] != "boundary-refused")
            {
                continue;
            }

            if (++refusals > MaximumRefusals)
            {
                throw new InvalidDataException("Replay refusal budget exceeded.");
            }

            if (!int.TryParse(fields[offsetColumn], NumberStyles.HexNumber, CultureInfo.InvariantCulture,
                    out var recordOffset) ||
                !int.TryParse(fields[indexColumn], NumberStyles.None, CultureInfo.InvariantCulture,
                    out var programIndex))
            {
                throw new InvalidDataException($"Invalid replay identity at row {rows}.");
            }

            var prefix =
                $"{fields[containerColumn]}\t{fields[nativeColumn]}\t{fields[stageColumn]}\t{recordOffset:X}\t{programIndex}\tboundary-refused\t";

            try
            {
                var data = Sgd5.ReadPayloadAt(archive, recordOffset, MaximumContainerBytes);

                if (data is null || !HashMatches(data, fields[containerColumn]))
                {
                    throw new InvalidDataException("Archive record identity mismatch.");
                }

                var programs = NativeProgramReader.Read(ShaderContainer.Parse(data));

                if ((uint)programIndex >= (uint)programs.Count ||
                    !HashMatches(programs[programIndex].Code, fields[nativeColumn]) ||
                    !string.Equals(programs[programIndex].Stage.ToString(), fields[stageColumn],
                        StringComparison.Ordinal))
                {
                    throw new InvalidDataException("Native program identity mismatch.");
                }

                var program = programs[programIndex];
                var prior = fields[detailColumn];
                var marker = prior.LastIndexOf("0x", StringComparison.Ordinal);
                var at = 0;

                if (marker >= 0 && int.TryParse(prior.AsSpan(marker + 2), NumberStyles.HexNumber,
                        CultureInfo.InvariantCulture, out var parsed) && parsed >= 0 && parsed < program.Code.Length
                    && (parsed & 3) == 0)
                {
                    at = parsed;
                }

                var start = Math.Max(0, at - 40);
                var end = Math.Min(program.Code.Length & ~3, at + 32);
                var words = new List<string>();

                for (var i = start; i < end; i += 4)
                {
                    words.Add($"{i:X4}:{BinaryPrimitives.ReadUInt32LittleEndian(program.Code.AsSpan(i, 4)):X8}");
                }

                var status = "boundary-decoded";
                string detail;

                try
                {
                    var decoded = Gfx10ControlFlow.Decode(program.Code);
                    detail = $"instructions={decoded.Length}; blocks={Gfx10ControlFlow.CountBlocks(decoded)}";
                    resolved++;
                }
                catch (Exception ex) when (ex is InvalidDataException or NotSupportedException or OverflowException)
                {
                    status = "boundary-refused";
                    detail = ex.Message;
                }

                report.WriteLine($"{prefix}{status}\t{at:X}\t{start:X}\t{string.Join(' ', words)}\t{Clean(detail)}");
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException or ArgumentException
                                           or NotSupportedException or OverflowException)
            {
                mismatches++;
                report.WriteLine($"{prefix}identity-or-read-error\t\t\t\t{Clean(ex.Message)}");
            }
        }

        output.WriteLine(
            $"[shader-replay] refused={refusals}; nowDecoded={resolved}; stillRefused={refusals - resolved - mismatches}; readErrors={mismatches}.");

        return mismatches == 0 ? 0 : 1;
    }

    private static bool HashMatches(ReadOnlySpan<byte> bytes, string expected)
    {
        return string.Equals(Convert.ToHexString(SHA256.HashData(bytes)), expected, StringComparison.Ordinal);
    }

    private static string Clean(string value)
    {
        return value.Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ');
    }
}
