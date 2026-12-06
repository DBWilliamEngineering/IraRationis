// /*
//  * @file ShaderReplayCommand.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Cli\Commands\ShaderReplayCommand.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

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

    internal static int Execute(
        string[] args,
        TextWriter output)
    {
        if (args.Length != 3)
        {
            output.WriteLine(value: "Usage: irx shader-replay <shaders.rpf> <programs.tsv> <report.tsv>");

            return 2;
        }

        var archivePath = Path.GetFullPath(path: args[0]);
        var manifestPath = Path.GetFullPath(path: args[1]);
        var reportPath = Path.GetFullPath(path: args[2]);

        if (reportPath.Equals(
                value: archivePath,
                comparisonType: StringComparison.OrdinalIgnoreCase)
            || reportPath.Equals(
                value: manifestPath,
                comparisonType: StringComparison.OrdinalIgnoreCase)
            || new FileInfo(fileName: manifestPath).Length > MaximumManifestBytes)
        {
            throw new InvalidDataException(message: "Invalid replay input or output path.");
        }

        using var archive = File.OpenRead(path: archivePath);
        using var manifest = new StreamReader(path: manifestPath);

        var header = manifest
                .ReadLine()
                ?.Split(separator: '\t')
            ?? throw new InvalidDataException(message: "Missing census header.");

        int Column(
            string name)
        {
            var index = Array.IndexOf(
                array: header,
                value: name);

            return index >= 0
                ? index
                : throw new InvalidDataException(message: $"Missing census column {name}.");
        }

        var offsetColumn = Column(name: "recordOffset");
        var indexColumn = Column(name: "programIndex");
        var containerColumn = Column(name: "containerSha256");
        var nativeColumn = Column(name: "nativeSha256");
        var statusColumn = Column(name: "status");
        var stageColumn = Column(name: "stage");
        var detailColumn = Column(name: "detail");

        using var report = new StreamWriter(
            path: reportPath,
            append: false);

        report.WriteLine(
            value:
            "containerSha256\tnativeSha256\tstage\trecordOffset\tprogramIndex\tpriorStatus\tnewStatus\tpriorOffset\twindowStart\twindowWords\tdetail");

        var rows = 0;
        var refusals = 0;
        var resolved = 0;
        var mismatches = 0;

        while (manifest.ReadLine() is { } line)
        {
            if (++rows > MaximumRows)
            {
                throw new InvalidDataException(message: "Census row budget exceeded.");
            }

            var fields = line.Split(separator: '\t');

            if (fields.Length != header.Length)
            {
                throw new InvalidDataException(message: $"Malformed census row {rows}.");
            }

            if (fields[statusColumn] != "boundary-refused")
            {
                continue;
            }

            if (++refusals > MaximumRefusals)
            {
                throw new InvalidDataException(message: "Replay refusal budget exceeded.");
            }

            if (!int.TryParse(
                    s: fields[offsetColumn],
                    style: NumberStyles.HexNumber,
                    provider: CultureInfo.InvariantCulture,
                    result: out var recordOffset)
                || !int.TryParse(
                    s: fields[indexColumn],
                    style: NumberStyles.None,
                    provider: CultureInfo.InvariantCulture,
                    result: out var programIndex))
            {
                throw new InvalidDataException(message: $"Invalid replay identity at row {rows}.");
            }

            var prefix =
                $"{fields[containerColumn]}\t{fields[nativeColumn]}\t{fields[stageColumn]}\t{recordOffset:X}\t{programIndex}\tboundary-refused\t";

            try
            {
                var data = Sgd5.ReadPayloadAt(
                    file: archive,
                    markerOffset: recordOffset,
                    maximumPayloadBytes: MaximumContainerBytes);

                if (data is null
                    || !HashMatches(
                        bytes: data,
                        expected: fields[containerColumn]))
                {
                    throw new InvalidDataException(message: "Archive record identity mismatch.");
                }

                var programs = NativeProgramReader.Read(container: ShaderContainer.Parse(memory: data));

                if ((uint)programIndex >= (uint)programs.Count
                    || !HashMatches(
                        bytes: programs[index: programIndex].Code,
                        expected: fields[nativeColumn])
                    || !string.Equals(
                        a: programs[index: programIndex]
                            .Stage.ToString(),
                        b: fields[stageColumn],
                        comparisonType: StringComparison.Ordinal))
                {
                    throw new InvalidDataException(message: "Native program identity mismatch.");
                }

                var program = programs[index: programIndex];
                var prior = fields[detailColumn];

                var marker = prior.LastIndexOf(
                    value: "0x",
                    comparisonType: StringComparison.Ordinal);

                var at = 0;

                if (marker >= 0
                    && int.TryParse(
                        s: prior.AsSpan(start: marker + 2),
                        style: NumberStyles.HexNumber,
                        provider: CultureInfo.InvariantCulture,
                        result: out var parsed)
                    && parsed >= 0
                    && parsed < program.Code.Length
                    && (parsed & 3) == 0)
                {
                    at = parsed;
                }

                var start = Math.Max(
                    val1: 0,
                    val2: at - 40);

                var end = Math.Min(
                    val1: program.Code.Length & ~3,
                    val2: at + 32);

                var words = new List<string>();

                for (var i = start; i < end; i += 4)
                {
                    words.Add(
                        item:
                        $"{i:X4}:{BinaryPrimitives.ReadUInt32LittleEndian(source: program.Code.AsSpan(start: i, length: 4)):X8}");
                }

                var status = "boundary-decoded";
                string detail;

                try
                {
                    var decoded = Gfx10ControlFlow.Decode(code: program.Code);

                    detail
                        = $"instructions={decoded.Length}; blocks={Gfx10ControlFlow.CountBlocks(instructions: decoded)}";

                    resolved++;
                }
                catch (Exception ex) when (ex is InvalidDataException or NotSupportedException or OverflowException)
                {
                    status = "boundary-refused";
                    detail = ex.Message;
                }

                report.WriteLine(
                    value:
                    $"{prefix}{status}\t{at:X}\t{start:X}\t{string.Join(separator: ' ', values: words)}\t{Clean(value: detail)}");
            }
            catch (Exception ex) when (ex is InvalidDataException
                                           or IOException
                                           or ArgumentException
                                           or NotSupportedException
                                           or OverflowException)
            {
                mismatches++;
                report.WriteLine(value: $"{prefix}identity-or-read-error\t\t\t\t{Clean(value: ex.Message)}");
            }
        }

        output.WriteLine(
            value:
            $"[shader-replay] refused={refusals}; nowDecoded={resolved}; stillRefused={refusals - resolved - mismatches}; readErrors={mismatches}.");

        return mismatches == 0
            ? 0
            : 1;
    }

    private static bool HashMatches(
        ReadOnlySpan<byte> bytes,
        string expected)
    {
        return string.Equals(
            a: Convert.ToHexString(inArray: SHA256.HashData(source: bytes)),
            b: expected,
            comparisonType: StringComparison.Ordinal);
    }

    private static string Clean(
        string value)
    {
        return value
            .Replace(
                oldChar: '\t',
                newChar: ' ')
            .Replace(
                oldChar: '\r',
                newChar: ' ')
            .Replace(
                oldChar: '\n',
                newChar: ' ');
    }
}
