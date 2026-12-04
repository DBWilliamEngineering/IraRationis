// SPDX-License-Identifier: GPL-3.0-or-later

using System.IO.Compression;
using System.Security.Cryptography;
using IraRationis.Graphics.RootSignatures;
using IraRationis.Shaders.Compute;
using IraRationis.Shaders.Compute.Models;

namespace IraRationis.Runtime.Tests.Contracts;

/// <summary>Runs the production buffer-store classifier over local evidence without launching the guest.</summary>
internal static class BufferStoreCorpus
{
    private const int MaximumManifestBytes = 16 * 1024 * 1024;
    private const int MaximumEntries = 100_000;
    private const int MaximumRootBytes = 1024 * 1024;

    internal static int Run(string archivePath)
    {
        using var archive = ZipFile.OpenRead(archivePath);

        if (archive.Entries.Count > MaximumEntries)
        {
            throw new InvalidDataException("Corpus entry count exceeds the audit budget.");
        }

        var manifest = archive.Entries.Single(entry =>
            entry.FullName.EndsWith("/pipeline-inventory/manifest-r24.tsv", StringComparison.Ordinal) ||
            entry.FullName == "pipeline-inventory/manifest-r24.tsv");

        if (manifest.Length is <= 0 or > MaximumManifestBytes)
        {
            throw new InvalidDataException("Corpus manifest exceeds the audit budget.");
        }

        var prefix = manifest.FullName[..(manifest.FullName.LastIndexOf('/') + 1)];
        using var reader = new StreamReader(manifest.Open());

        if (reader.ReadLine() != "stage\tcontainerSha256\trootSha256\tbytes\tnativePrograms\tcapability")
        {
            throw new InvalidDataException("Unrecognized pipeline inventory schema.");
        }

        var total = 0;
        var eligible = 0;
        var accepted = 0;
        var regressions = 0;
        var lines = 0;
        var seen = new HashSet<(string Shader, string Root)>();
        Console.WriteLine("shader\troot\tstatus\ttyped\tindexed\tstrided\tnativeStride\tbyteOffset\twordsPerStore\tpreviousClass");

        while (reader.ReadLine() is { } line)
        {
            if (++lines > MaximumEntries || line.Length > 8192)
            {
                throw new InvalidDataException("Corpus manifest row budget exceeded.");
            }

            var fields = line.Split('\t');

            if (fields.Length != 6)
            {
                throw new InvalidDataException("Invalid pipeline inventory row.");
            }

            if (fields[0] != "compute")
            {
                continue;
            }

            var shader = fields[1];
            var root = fields[2];
            var previous = fields[5];

            if (!IsHash(shader) || !IsHash(root) || !int.TryParse(fields[3], out var length) || length <= 0)
            {
                throw new InvalidDataException("Invalid compute identity or length.");
            }

            if (!seen.Add((shader, root)))
            {
                continue;
            }

            total++;
            NativeBufferStorePlan? plan = null;
            var status = "outside-store-size-budget";

            if (length <= NativeBufferStoreCompiler.MaximumContainerBytes)
            {
                eligible++;
                var code = ReadVerified(archive, prefix + shader + ".cdxil", shader,
                    NativeBufferStoreCompiler.MaximumContainerBytes);

                if (code.Length != length)
                {
                    throw new InvalidDataException("Shader size differs from the manifest.");
                }

                plan = NativeBufferStoreCompiler.Translate(code);
                status = "outside-store-semantic-subset";

                if (plan is { } decoded)
                {
                    var rootBytes = ReadVerified(archive, prefix + root + ".root.bin", root, MaximumRootBytes);
                    var rootAccepted = RootDescriptorResolver.HasSingleComputeUavTable(rootBytes, decoded.Output.Slot,
                        decoded.Indexed ? NativeBufferStorePlan.CountRootSlot : null);
                    status = rootAccepted ? "plan-and-root-admitted" : "root-refused";

                    if (rootAccepted)
                    {
                        accepted++;
                    }
                }
            }

            if (previous.StartsWith("native-", StringComparison.Ordinal) &&
                previous.EndsWith("-buffer-store", StringComparison.Ordinal) && status != "plan-and-root-admitted")
            {
                regressions++;
            }

            var expectedOffsetStride = shader switch
            {
                "F5E65C068570E1E961786221F37D966C4E9C26A8F601DEB4FBE0DEFF603BA4E5" => 64U,
                "558A02972F49A3BFE3957EA68F8E5E423DCA5785E9B8A50EBA6F032864418668" => 56U,
                _ => 0U
            };

            if (expectedOffsetStride != 0 && (status != "plan-and-root-admitted" ||
                plan is not { } expected || expected.Typed || expected.Indexed || expected.Strided ||
                expected.ByteOffset != 12 || expected.WordsPerStore != 1 || expected.First != 1 ||
                expected.Output.ShapeOrStride != expectedOffsetStride))
            {
                regressions++;
            }

            Console.WriteLine($"{shader}\t{root}\t{status}\t{plan?.Typed}\t{plan?.Indexed}\t{plan?.Strided}\t" +
                              $"{plan?.Output.ShapeOrStride}\t{plan?.ByteOffset}\t{plan?.WordsPerStore}\t{previous}");
        }

        Console.Error.WriteLine($"Buffer-store corpus: total={total}; eligible={eligible}; admitted={accepted}; " +
                                $"previousClassificationRegressions={regressions}; CPU only; live backing unverified.");

        return regressions == 0 ? 0 : 1;
    }

    private static bool IsHash(string value)
    {
        return value.Length == 64 && value.All(char.IsAsciiHexDigit);
    }

    private static byte[] ReadVerified(ZipArchive archive, string name, string hash, int maximumBytes)
    {
        var entry = archive.GetEntry(name) ?? throw new InvalidDataException($"Missing corpus blob: {name}");

        if (entry.Length <= 0 || entry.Length > maximumBytes)
        {
            throw new InvalidDataException("Corpus blob exceeds the audit budget.");
        }

        using var stream = entry.Open();
        var bytes = new byte[(int)entry.Length];
        stream.ReadExactly(bytes);

        if (stream.ReadByte() != -1 || !Convert.ToHexString(SHA256.HashData(bytes)).Equals(hash,
                StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("Corpus blob identity differs.");
        }

        return bytes;
    }
}
