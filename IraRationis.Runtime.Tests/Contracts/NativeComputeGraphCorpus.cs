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

    internal static int Run(string archivePath, string reportPath)
    {
        using var archive = ZipFile.OpenRead(archivePath);

        if (archive.Entries.Count > MaximumEntries)
        {
            throw new InvalidDataException("Capture archive entry budget exceeded.");
        }

        var manifest = archive.Entries.Single(entry =>
            entry.FullName.EndsWith("/pipeline-inventory/manifest-r24.tsv", StringComparison.Ordinal) ||
            entry.FullName == "pipeline-inventory/manifest-r24.tsv");

        if (manifest.Length <= 0 || manifest.Length > MaximumManifestBytes)
        {
            throw new InvalidDataException("Capture manifest extent refused.");
        }

        var prefix = manifest.FullName[..(manifest.FullName.Length - "manifest-r24.tsv".Length)];
        var entries = new Dictionary<string, ZipArchiveEntry>(StringComparer.Ordinal);

        foreach (var entry in archive.Entries)
        {
            if (entry.FullName.StartsWith(prefix, StringComparison.Ordinal) &&
                (entry.FullName.EndsWith(".cdxil", StringComparison.Ordinal) ||
                 entry.FullName.EndsWith(".root.bin", StringComparison.Ordinal)) &&
                !entries.TryAdd(entry.FullName, entry))
            {
                throw new InvalidDataException("Duplicate shader archive entry.");
            }
        }

        using var input = new StreamReader(manifest.Open());
        using var report = new StreamWriter(new FileStream(reportPath, FileMode.CreateNew, FileAccess.Write));
        var header = input.ReadLine();

        if (header != "stage\tcontainerSha256\trootSha256\tbytes\tnativePrograms\tcapability")
        {
            throw new InvalidDataException("Unexpected pipeline inventory header.");
        }

        report.WriteLine("shader\troot\tstatus\tbodySha256\twave\tvgpr\tsgpr\tlocalBytes\tcodeBytes\tresources\trootEntries\t" +
                         "instructions\tblocks\tedges\tbackwardEdges\topcodeForms\tdetail");
        var verifiedRoots = new HashSet<string>(StringComparer.Ordinal);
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

            var fields = line.Split('\t');

            if (fields.Length != 6)
            {
                throw new InvalidDataException("Unexpected pipeline inventory row.");
            }

            if (fields[0] != "compute")
            {
                continue;
            }

            total++;

            if (total > MaximumEntries)
            {
                throw new InvalidDataException("Compute inventory row budget exceeded.");
            }

            var identity = fields[1];
            var root = fields[2];

            if (!IsHash(identity) || !IsHash(root) ||
                !entries.TryGetValue(prefix + identity + ".cdxil", out var entry) ||
                !int.TryParse(fields[3], out var declared) || declared <= 0 || declared > MaximumContainerBytes ||
                entry.Length != declared ||
                !VerifyRoot(entries, prefix, root, verifiedRoots))
            {
                WriteFailure(report, identity, root, "integrity-refused", "Invalid identity or container extent");
                integrityFailures++;

                continue;
            }

            var bytes = new byte[declared];

            using (var stream = entry.Open())
            {
                stream.ReadExactly(bytes);
            }

            if (!string.Equals(Convert.ToHexString(SHA256.HashData(bytes)), identity, StringComparison.Ordinal))
            {
                WriteFailure(report, identity, root, "integrity-refused", "SHA256 mismatch");
                integrityFailures++;

                continue;
            }

            try
            {
                var programs = NativeProgramReader.Read(ShaderContainer.Parse(bytes));

                if (programs is not [var program] || program.Stage != NativeShaderStage.Compute ||
                    !Rdna2EntryPrelude.TrySkip(program.Code, out var start))
                {
                    WriteFailure(report, identity, root, "structural-refused", "Native stage or entry prelude");

                    continue;
                }

                var resources = NativeBindingMetadata.ReadArchiveResources(program.UsedResources);
                var roots = NativeBindingMetadata.ReadArchiveRoots(program.RootLayout);
                var body = program.Code.AsSpan(start);
                var graph = Gfx10BlockGraph.Decode(body);
                var forms = new Dictionary<(Gfx10Encoding Encoding, int Opcode, int Bytes), int>();
                var backward = 0;

                foreach (var instruction in graph.Instructions)
                {
                    var key = (instruction.Encoding, instruction.Opcode, instruction.Bytes);
                    forms[key] = forms.GetValueOrDefault(key) + 1;

                    if ((instruction.Flow is Gfx10Flow.Jump or Gfx10Flow.Conditional) &&
                        instruction.Target <= instruction.Offset)
                    {
                        backward++;
                    }
                }

                var summary = string.Join(";", forms.OrderBy(pair => pair.Key.Encoding)
                    .ThenBy(pair => pair.Key.Opcode).ThenBy(pair => pair.Key.Bytes)
                    .Select(pair => $"{pair.Key.Encoding}:0x{pair.Key.Opcode:X}:{pair.Key.Bytes}:{pair.Value}"));
                var bodyHash = Convert.ToHexString(SHA256.HashData(body));
                report.WriteLine($"{identity}\t{root}\tstructurally-decoded\t{bodyHash}\t" +
                                 $"{(program.Wave64 ? 64 : 32)}\t{program.VectorRegisters}\t{program.ScalarRegisters}\t" +
                                 $"{program.LocalBytes}\t{program.Code.Length}\t{resources.Length}\t{roots.Length}\t" +
                                 $"{graph.Instructions.Length}\t{graph.Blocks.Length}\t{graph.EdgeCount}\t{backward}\t" +
                                 $"{summary}\tNo lowering or execution proof");
                decoded++;
            }
            catch (Exception exception) when (exception is InvalidDataException or NotSupportedException or
                                              IOException or OverflowException or ArgumentException)
            {
                WriteFailure(report, identity, root, "structural-refused", exception.Message);
            }
        }

        Console.WriteLine($"Native compute graph corpus: {decoded}/{total} structurally decoded; " +
                          $"integrity failures={integrityFailures}; no execution coverage implied.");

        return integrityFailures == 0 && total != 0 ? 0 : 1;
    }

    private static bool VerifyRoot(Dictionary<string, ZipArchiveEntry> entries, string prefix, string root,
        HashSet<string> verified)
    {
        if (verified.Contains(root))
        {
            return true;
        }

        if (!entries.TryGetValue(prefix + root + ".root.bin", out var entry) ||
            entry.Length <= 0 || entry.Length > MaximumContainerBytes)
        {
            return false;
        }

        using var stream = entry.Open();
        var bytes = new byte[(int)entry.Length];
        stream.ReadExactly(bytes);

        if (!string.Equals(Convert.ToHexString(SHA256.HashData(bytes)), root, StringComparison.Ordinal))
        {
            return false;
        }

        verified.Add(root);

        return true;
    }

    private static bool IsHash(string value)
    {
        return value.Length == 64 && value.All(character => character is >= '0' and <= '9' or >= 'A' and <= 'F');
    }

    private static void WriteFailure(TextWriter report, string identity, string root, string status, string detail)
    {
        static string Clean(string value)
        {
            return value.Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ');
        }

        report.WriteLine($"{Clean(identity)}\t{Clean(root)}\t{status}" + new string('\t', 14) + Clean(detail));
    }
}
