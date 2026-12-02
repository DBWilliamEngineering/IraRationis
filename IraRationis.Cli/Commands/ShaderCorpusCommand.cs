// SPDX-License-Identifier: GPL-3.0-or-later

using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using IraRationis.Game.Archives;
using IraRationis.Shaders.Containers;
using IraRationis.Shaders.Native;
using IraRationis.Shaders.Scalar;

namespace IraRationis.Cli.Commands;

internal static class ShaderCorpusCommand
{
    private const int MaxContainers = 100000;
    private const int MaxArchiveBytes = 512 * 1024 * 1024;
    private const int MaxRecords = 65536;
    private const long MaxDecodedBytes = 8L << 30;

    internal static int Execute(string[] args, TextWriter output)
    {
        if (args.Length is < 2 or > 3 || (args.Length == 3 &&
                                          (!int.TryParse(args[2], CultureInfo.InvariantCulture, out var parsed)
                                           || parsed is < 1 or > 16)))
        {
            output.WriteLine("Usage: irx shader-corpus <archive-or-directory> <report-directory> [workers:1..16]");

            return 2;
        }

        var jobs = args.Length == 3
            ? int.Parse(args[2], CultureInfo.InvariantCulture)
            : Math.Clamp(Environment.ProcessorCount / 2, 1, 8);
        var input = Path.GetFullPath(args[0]);
        var destination = Path.GetFullPath(args[1]);

        if (Directory.Exists(input) && Path.TrimEndingDirectorySeparator(input).Equals(
                Path.TrimEndingDirectorySeparator(destination), StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("Use a separate report directory.");
        }

        Directory.CreateDirectory(destination);
        var files = File.Exists(input)
            ? new[] { input }
            : Directory.EnumerateFiles(input, "*", new EnumerationOptions
            {
                RecurseSubdirectories = true,
                AttributesToSkip = FileAttributes.ReparsePoint,
                IgnoreInaccessible = false
            }).Where(static f => IsShaderFile(f)).Order(StringComparer.Ordinal).ToArray();

        if (files.Length == 0)
        {
            output.WriteLine(
                "No .sgd/.sgd5/.cdxil/.dxbc/.dxil files found. Provide an extracted shader archive explicitly.");

            return 1;
        }

        using var manifest = new StreamWriter(Path.Combine(destination, "programs.tsv"), false);
        using var errors = new StreamWriter(Path.Combine(destination, "errors.tsv"), false);
        manifest.WriteLine(
            "source\trecordOffset\tprogramIndex\tcontainerSha256\tnativeSha256\tstage\twave\trootLayoutSha256\tusedResourcesSha256\tstageMetadataSha256\tthreads\tvgprs\tsgprs\tldsBytes\tcodeBytes\tstatus\tinstructions\tblocks\tsaluLowering\twaveLowering\tloweringDetail\tdetail");
        errors.WriteLine("source\trecordOffset\treason");
        var gate = new Lock();
        var containers = new ConcurrentDictionary<string, byte>(StringComparer.Ordinal);
        var native = new HashSet<string>(StringComparer.Ordinal);
        var failures = new Dictionary<string, int>(StringComparer.Ordinal);
        var histogram = new Dictionary<(Gfx10Encoding Family, int Opcode), (long Instructions, int Programs)>();
        var records = 0;
        var uniqueContainers = 0;
        var duplicate = 0;
        var programCount = 0;
        var boundaryDecoded = 0;
        var scalarLowered = 0;
        var waveLowered = 0;
        var loweringFailures = new Dictionary<string, int>(StringComparer.Ordinal);
        var failedFiles = 0;

        void Error(string source, int offset, string message)
        {
            lock (gate)
            {
                errors.WriteLine($"{Clean(source)}\t{offset:X}\t{Clean(message)}");
            }
        }

        void Process(string file, int offset, byte[]? bytes)
        {
            Interlocked.Increment(ref records);

            if (bytes is null)
            {
                Error(file, offset, "unpack failed");

                return;
            }

            if (!bytes.AsSpan().StartsWith("DXBC"u8))
            {
                return;
            }

            var hash = Hash(bytes);

            if (!containers.TryAdd(hash, 0))
            {
                Interlocked.Increment(ref duplicate);

                return;
            }

            if (Interlocked.Increment(ref uniqueContainers) > MaxContainers)
            {
                throw new InvalidDataException("Shader corpus container budget exceeded.");
            }

            IReadOnlyList<NativeProgram> programs;

            try
            {
                programs = NativeProgramReader.Read(ShaderContainer.Parse(bytes));
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException or ArgumentException
                                           or OverflowException or NotSupportedException)
            {
                Error(file, offset, ex.Message);

                return;
            }

            if (programs.Count == 0)
            {
                Error(file, offset, "container has no extracted native programs");

                return;
            }

            for (var index = 0; index < programs.Count; index++)
            {
                var p = programs[index];
                var codeHash = Hash(p.Code);
                Gfx10Instruction[]? instructions = null;
                var status = "boundary-decoded";
                var detail = "";
                var scalar = "not-attempted";
                var wave = "not-attempted";
                var lowerDetail = "";
                var blockCount = 0;

                try
                {
                    instructions = Gfx10ControlFlow.Decode(p.Code);
                    blockCount = Gfx10ControlFlow.CountBlocks(instructions);

                    if (instructions.All(static i => i.Encoding is Gfx10Encoding.Sop1 or Gfx10Encoding.Sop2 or
                            Gfx10Encoding.Sopc or Gfx10Encoding.Sopp or Gfx10Encoding.Sopk))
                    {
                        try
                        {
                            _ = ScalarFlowCompiler.Lower(p.Code);
                            scalar = "register-kernel-hlsl";
                        }
                        catch (NotSupportedException ex)
                        {
                            scalar = "refused";
                            detail = ex.Message;
                        }
                    }
                    else
                    {
                        scalar = "requires-stage-semantics";
                    }

                    try
                    {
                        _ = WaveRegisterCompiler.Lower(p.Code, p.Wave64, checked((int)Math.Max(p.VectorRegisters, 1U)));
                        wave = "register-wave-hlsl";
                    }
                    catch (NotSupportedException ex)
                    {
                        wave = "refused";
                        lowerDetail = ex.Message;
                    }
                }
                catch (Exception ex) when (ex is InvalidDataException or NotSupportedException or OverflowException)
                {
                    status = "boundary-refused";
                    detail = ex.Message;
                }

                lock (gate)
                {
                    programCount++;
                    native.Add(codeHash);

                    if (instructions is not null)
                    {
                        boundaryDecoded++;

                        foreach (var group in instructions.GroupBy(static i => (i.Encoding, i.Opcode)))
                        {
                            var value = histogram.GetValueOrDefault(group.Key);
                            histogram[group.Key] = (value.Instructions + group.Count(), value.Programs + 1);
                        }
                    }
                    else
                    {
                        var reason = detail.Split(" at 0x", 2)[0];
                        failures[reason] = failures.GetValueOrDefault(reason) + 1;
                    }

                    if (scalar == "register-kernel-hlsl")
                    {
                        scalarLowered++;
                    }

                    if (wave == "register-wave-hlsl")
                    {
                        waveLowered++;
                    }
                    else if (wave == "refused")
                    {
                        var reason = lowerDetail.Split(" at 0x", 2)[0];
                        loweringFailures[reason] = loweringFailures.GetValueOrDefault(reason) + 1;
                    }

                    manifest.WriteLine(
                        $"{Clean(file)}\t{offset:X}\t{index}\t{hash}\t{codeHash}\t{p.Stage}\t{(p.Wave64 ? 64 : 32)}\t" +
                        $"{Hash(p.RootLayout)}\t{Hash(p.UsedResources)}\t{Hash(p.StageMetadata)}\t{(p.Threads == null ? "na" : string.Join("x", p.Threads))}\t"
                        +
                        $"{p.VectorRegisters}\t{p.ScalarRegisters}\t{p.LocalBytes}\t{p.Code.Length}\t{status}\t{instructions?.Length ?? 0}\t{blockCount}\t{scalar}\t{wave}\t{Clean(lowerDetail)}\t{Clean(detail)}");
                }
            }
        }

        foreach (var file in files)
        {
            try
            {
                var info = new FileInfo(file);

                if (info.Length > MaxArchiveBytes)
                {
                    throw new InvalidDataException("Archive exceeds 512 MiB; split or extract it before census.");
                }

                var data = File.ReadAllBytes(file);

                if (data.AsSpan().StartsWith("DXBC"u8))
                {
                    Process(file, 0, data);
                }
                else
                {
                    // Parallelize decode, but enumerate records in one producer and enforce limits before decompression.
                    var archiveRecords = new List<Sgd5Record>();
                    long unpacked = 0;

                    foreach (var record in Sgd5.Records(data))
                    {
                        unpacked += record.UnpackedSize;

                        if (archiveRecords.Count == MaxRecords || unpacked > MaxDecodedBytes)
                        {
                            throw new InvalidDataException(
                                "Shader archive record or decompressed byte budget exceeded.");
                        }

                        archiveRecords.Add(record);
                    }

                    if (archiveRecords.Count == 0)
                    {
                        Error(file, 0, "no recognized SGD5 records");
                        failedFiles++;
                    }

                    Parallel.ForEach(archiveRecords, new ParallelOptions { MaxDegreeOfParallelism = jobs }, record =>
                    {
                        Process(file, record.Offset, record.Unpack());
                    });
                }

                manifest.Flush();
                errors.Flush();
                output.WriteLine(
                    $"Census: {Path.GetFileName(file)}; unique containers={uniqueContainers}; programs={programCount}; boundaryDecoded={boundaryDecoded}.");
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException
                                           or ArgumentException or AggregateException)
            {
                Error(file, 0, ex.Message);
                failedFiles++;
            }
        }

        using (var counts = new StreamWriter(Path.Combine(destination, "opcodes.tsv"), false))
        {
            counts.WriteLine("encoding\topcode\toccurrences\tprograms");

            foreach (var entry in histogram.OrderByDescending(static x => x.Value.Programs)
                         .ThenBy(static x => x.Key.Family).ThenBy(static x => x.Key.Opcode))
            {
                counts.WriteLine(
                    $"{entry.Key.Family}\t0x{entry.Key.Opcode:X}\t{entry.Value.Instructions}\t{entry.Value.Programs}");
            }
        }

        using (var refusal = new StreamWriter(Path.Combine(destination, "decode-refusals.tsv"), false))
        {
            refusal.WriteLine("reason\tprograms");

            foreach (var entry in failures.OrderByDescending(static x => x.Value))
            {
                refusal.WriteLine($"{Clean(entry.Key)}\t{entry.Value}");
            }
        }

        using (var refusal = new StreamWriter(Path.Combine(destination, "lowering-refusals.tsv"), false))
        {
            refusal.WriteLine("reason\tprograms");

            foreach (var entry in loweringFailures.OrderByDescending(static x => x.Value))
            {
                refusal.WriteLine($"{Clean(entry.Key)}\t{entry.Value}");
            }
        }

        var summary = $"records={records}; duplicateContainers={duplicate}; uniqueContainers={uniqueContainers}; " +
                      $"nativePrograms={programCount}; uniqueNativeBodies={native.Count}; boundaryDecoded={boundaryDecoded}; "
                      +
                      $"scalarRegisterHlsl={scalarLowered}; waveRegisterHlsl={waveLowered}; failedFiles={failedFiles}; hostStageTranslated=not-measured; PSOs=not-measured";
        File.WriteAllText(Path.Combine(destination, "summary.txt"), summary + Environment.NewLine);
        output.WriteLine(summary);

        return failedFiles == 0 && programCount != 0 ? 0 : 1;
    }

    private static bool IsShaderFile(string file)
    {
        return Path.GetExtension(file).ToLowerInvariant() is ".sgd" or ".sgd5" or ".cdxil" or ".dxbc" or ".dxil";
    }

    private static string Hash(ReadOnlySpan<byte> data)
    {
        return Convert.ToHexString(SHA256.HashData(data));
    }

    private static string Clean(string value)
    {
        return value.Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ');
    }
}
