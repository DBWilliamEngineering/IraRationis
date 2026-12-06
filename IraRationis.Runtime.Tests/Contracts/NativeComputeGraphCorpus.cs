// /*
//  * @file NativeComputeGraphCorpus.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Runtime.Tests\Contracts\NativeComputeGraphCorpus.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

/*
 * @file NativeComputeGraphCorpus.cs
 * @description Bounded offline corpus replay through the IRX native reader and structural graph builder.
 * @details Streams local captures, writes metadata only, and never admits runtime execution.
 * SPDX-License-Identifier: GPL-3.0-or-later
 */

using System.IO.Compression;
using System.Security.Cryptography;
using IraRationis.Shaders.Containers;
using IraRationis.Shaders.Native;
using IraRationis.Shaders.Native.Models;

namespace IraRationis.Runtime.Tests.Contracts;

internal static class NativeComputeGraphCorpus
{
    private const int MaximumEntries = 100_000;

    private const int MaximumManifestBytes = 32 * 1024 * 1024;

    private const int MaximumContainerBytes = 16 * 1024 * 1024;

    internal static int Run(
        string archivePath,
        string reportPath)
    {
        using var archive = ZipFile.OpenRead(archiveFileName: archivePath);

        if (archive.Entries.Count > MaximumEntries)
        {
            throw new InvalidDataException(message: "Capture archive entry budget exceeded.");
        }

        var manifest = archive.Entries.Single(
            predicate: entry =>
                entry.FullName.EndsWith(
                    value: "/pipeline-inventory/manifest-r24.tsv",
                    comparisonType: StringComparison.Ordinal)
                || entry.FullName == "pipeline-inventory/manifest-r24.tsv");

        if (manifest.Length <= 0 || manifest.Length > MaximumManifestBytes)
        {
            throw new InvalidDataException(message: "Capture manifest extent refused.");
        }

        var prefix = manifest.FullName[..(manifest.FullName.Length - "manifest-r24.tsv".Length)];
        var entries = new Dictionary<string, ZipArchiveEntry>(comparer: StringComparer.Ordinal);

        foreach (var entry in archive.Entries)
        {
            if (entry.FullName.StartsWith(
                    value: prefix,
                    comparisonType: StringComparison.Ordinal)
                && (entry.FullName.EndsWith(
                        value: ".cdxil",
                        comparisonType: StringComparison.Ordinal)
                    || entry.FullName.EndsWith(
                        value: ".root.bin",
                        comparisonType: StringComparison.Ordinal))
                && !entries.TryAdd(
                    key: entry.FullName,
                    value: entry))
            {
                throw new InvalidDataException(message: "Duplicate shader archive entry.");
            }
        }

        using var input = new StreamReader(stream: manifest.Open());

        using var report = new StreamWriter(
            stream: new FileStream(
                path: reportPath,
                mode: FileMode.CreateNew,
                access: FileAccess.Write));

        var header = input.ReadLine();

        if (header != "stage\tcontainerSha256\trootSha256\tbytes\tnativePrograms\tcapability")
        {
            throw new InvalidDataException(message: "Unexpected pipeline inventory header.");
        }

        report.WriteLine(
            value: "shader\troot\tstatus\tbodySha256\twave\tvgpr\tsgpr\tlocalBytes\tcodeBytes\tresources\trootEntries\t"
            + "instructions\tblocks\tedges\tbackwardEdges\topcodeForms\tdetail");

        var verifiedRoots = new HashSet<string>(comparer: StringComparer.Ordinal);
        var total = 0;
        var decoded = 0;
        var integrityFailures = 0;
        string? line;

        while ((line = input.ReadLine()) is not null)
        {
            if (line.Length == 0)
            {
                continue;
            }

            var fields = line.Split(separator: '\t');

            if (fields.Length != 6)
            {
                throw new InvalidDataException(message: "Unexpected pipeline inventory row.");
            }

            if (fields[0] != "compute")
            {
                continue;
            }

            total++;

            if (total > MaximumEntries)
            {
                throw new InvalidDataException(message: "Compute inventory row budget exceeded.");
            }

            var identity = fields[1];
            var root = fields[2];

            if (!IsHash(value: identity)
                || !IsHash(value: root)
                || !entries.TryGetValue(
                    key: prefix + identity + ".cdxil",
                    value: out var entry)
                || !int.TryParse(
                    s: fields[3],
                    result: out var declared)
                || declared <= 0
                || declared > MaximumContainerBytes
                || entry.Length != declared
                || !VerifyRoot(
                    entries: entries,
                    prefix: prefix,
                    root: root,
                    verified: verifiedRoots))
            {
                WriteFailure(
                    report: report,
                    identity: identity,
                    root: root,
                    status: "integrity-refused",
                    detail: "Invalid identity or container extent");

                integrityFailures++;

                continue;
            }

            var bytes = new byte[declared];

            using (var stream = entry.Open())
            {
                stream.ReadExactly(buffer: bytes);
            }

            if (!string.Equals(
                    a: Convert.ToHexString(inArray: SHA256.HashData(source: bytes)),
                    b: identity,
                    comparisonType: StringComparison.Ordinal))
            {
                WriteFailure(
                    report: report,
                    identity: identity,
                    root: root,
                    status: "integrity-refused",
                    detail: "SHA256 mismatch");

                integrityFailures++;

                continue;
            }

            try
            {
                var programs = NativeProgramReader.Read(container: ShaderContainer.Parse(memory: bytes));

                if (programs is not [var program]
                    || program.Stage != NativeShaderStage.Compute
                    || !Rdna2EntryPrelude.TrySkip(
                        code: program.Code,
                        offset: out var start))
                {
                    WriteFailure(
                        report: report,
                        identity: identity,
                        root: root,
                        status: "structural-refused",
                        detail: "Native stage or entry prelude");

                    continue;
                }

                var resources = NativeBindingMetadata.ReadArchiveResources(table: program.UsedResources);
                var roots = NativeBindingMetadata.ReadArchiveRoots(layout: program.RootLayout);
                var body = program.Code.AsSpan(start: start);
                var graph = Gfx10BlockGraph.Decode(executable: body);
                var forms = new Dictionary<(Gfx10Encoding Encoding, int Opcode, int Bytes), int>();
                var backward = 0;

                foreach (var instruction in graph.Instructions)
                {
                    var key = (instruction.Encoding, instruction.Opcode, instruction.Bytes);
                    forms[key: key] = forms.GetValueOrDefault(key: key) + 1;

                    if (instruction.Flow is Gfx10Flow.Jump or Gfx10Flow.Conditional
                        && instruction.Target <= instruction.Offset)
                    {
                        backward++;
                    }
                }

                var summary = string.Join(
                    separator: ";",
                    values: forms
                        .OrderBy(keySelector: pair => pair.Key.Encoding)
                        .ThenBy(keySelector: pair => pair.Key.Opcode)
                        .ThenBy(keySelector: pair => pair.Key.Bytes)
                        .Select(
                            selector: pair =>
                                $"{pair.Key.Encoding}:0x{pair.Key.Opcode:X}:{pair.Key.Bytes}:{pair.Value}"));

                var bodyHash = Convert.ToHexString(inArray: SHA256.HashData(source: body));

                report.WriteLine(
                    value: $"{identity}\t{root}\tstructurally-decoded\t{bodyHash}\t"
                    + $"{(program.Wave64 ? 64 : 32)}\t{program.VectorRegisters}\t{program.ScalarRegisters}\t"
                    + $"{program.LocalBytes}\t{program.Code.Length}\t{resources.Length}\t{roots.Length}\t"
                    + $"{graph.Instructions.Length}\t{graph.Blocks.Length}\t{graph.EdgeCount}\t{backward}\t"
                    + $"{summary}\tNo lowering or execution proof");

                decoded++;
            }
            catch (Exception exception) when (exception is InvalidDataException
                                                  or NotSupportedException
                                                  or IOException
                                                  or OverflowException
                                                  or ArgumentException)
            {
                WriteFailure(
                    report: report,
                    identity: identity,
                    root: root,
                    status: "structural-refused",
                    detail: exception.Message);
            }
        }

        Console.WriteLine(
            value: $"Native compute graph corpus: {decoded}/{total} structurally decoded; "
            + $"integrity failures={integrityFailures}; no execution coverage implied.");

        return integrityFailures == 0 && total != 0
            ? 0
            : 1;
    }

    private static bool VerifyRoot(
        Dictionary<string, ZipArchiveEntry> entries,
        string prefix,
        string root,
        HashSet<string> verified)
    {
        if (verified.Contains(item: root))
        {
            return true;
        }

        if (!entries.TryGetValue(
                key: prefix + root + ".root.bin",
                value: out var entry)
            || entry.Length <= 0
            || entry.Length > MaximumContainerBytes)
        {
            return false;
        }

        using var stream = entry.Open();
        var bytes = new byte[(int)entry.Length];
        stream.ReadExactly(buffer: bytes);

        if (!string.Equals(
                a: Convert.ToHexString(inArray: SHA256.HashData(source: bytes)),
                b: root,
                comparisonType: StringComparison.Ordinal))
        {
            return false;
        }

        verified.Add(item: root);

        return true;
    }

    private static bool IsHash(
        string value)
    {
        return value.Length == 64
            && value.All(predicate: character => character is >= '0' and <= '9' or >= 'A' and <= 'F');
    }

    private static void WriteFailure(
        TextWriter report,
        string identity,
        string root,
        string status,
        string detail)
    {
        static string Clean(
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

        report.WriteLine(
            value: $"{Clean(value: identity)}\t{Clean(value: root)}\t{status}"
            + new string(
                c: '\t',
                count: 14)
            + Clean(value: detail));
    }
}
