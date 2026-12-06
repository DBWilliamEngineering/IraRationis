// /*
//  * @file ShaderCorpusCommand.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Cli\Commands\ShaderCorpusCommand.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

/*
 * @file ShaderCorpusCommand.cs
 * @description Inventories captured shader programs, instruction coverage, and pipeline requirements.
 * @author Damon William
 * @date 2026-12-02
 *
 * SPDX-License-Identifier: GPL-3.0-or-later
 */

using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using IraRationis.Cli.Diagnostics;
using IraRationis.Game.Archives;
using IraRationis.Shaders.Containers;
using IraRationis.Shaders.Native;
using IraRationis.Shaders.Scalar;

namespace IraRationis.Cli.Commands;

internal static class ShaderCorpusCommand
{
    private const int MaxContainers = 100000;

    private const int MaxInputFiles = 100000;

    private const int MaxArchiveBytes = 512 * 1024 * 1024;

    private const int MaxRecords = 65536;

    private const long MaxDecodedBytes = 8L << 30;

    private const int ProgressInterval = 256;

    internal static int Execute(
        string[] args,
        TextWriter output)
    {
        if (args.Length is < 2 or > 3
            || (args.Length == 3
                && (!int.TryParse(
                        s: args[2],
                        provider: CultureInfo.InvariantCulture,
                        result: out var parsed)
                    || parsed is < 1 or > 16)))
        {
            output.WriteLine(
                value: "Usage: irx shader-corpus <archive-or-directory> <report-directory> [workers:1..16]");

            return 2;
        }

        var jobs = args.Length == 3
            ? int.Parse(
                s: args[2],
                provider: CultureInfo.InvariantCulture)
            : Math.Clamp(
                value: Environment.ProcessorCount / 2,
                min: 1,
                max: 8);

        var input = Path.GetFullPath(path: args[0]);
        var destination = Path.GetFullPath(path: args[1]);

        if (Directory.Exists(path: input)
            && Path
                .TrimEndingDirectorySeparator(path: input)
                .Equals(
                    value: Path.TrimEndingDirectorySeparator(path: destination),
                    comparisonType: StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException(message: "Use a separate report directory.");
        }

        Directory.CreateDirectory(path: destination);

        var files = File.Exists(path: input)
            ? new[] { input }
            : Directory
                .EnumerateFiles(
                    path: input,
                    searchPattern: "*",
                    enumerationOptions: new EnumerationOptions
                    {
                        RecurseSubdirectories = true,
                        AttributesToSkip = FileAttributes.ReparsePoint,
                        IgnoreInaccessible = false
                    })
                .Where(predicate: static filePath => IsShaderFile(file: filePath))
                .Take(count: MaxInputFiles + 1)
                .Order(comparer: StringComparer.Ordinal)
                .ToArray();

        if (files.Length > MaxInputFiles)
        {
            throw new InvalidDataException(message: "Shader corpus input file budget exceeded.");
        }

        if (files.Length == 0)
        {
            output.WriteLine(
                value: "No .sgd/.sgd5/.cdxil/.dxbc/.dxil files found. Provide an extracted shader archive explicitly.");

            return 1;
        }

        using var manifest = new StreamWriter(
            path: Path.Combine(
                path1: destination,
                path2: "programs.tsv"),
            append: false);

        using var errors = new StreamWriter(
            path: Path.Combine(
                path1: destination,
                path2: "errors.tsv"),
            append: false);

        using var signatures = new StreamWriter(
            path: Path.Combine(
                path1: destination,
                path2: "signatures.tsv"),
            append: false);

        using var bindings = new StreamWriter(
            path: Path.Combine(
                path1: destination,
                path2: "bindings.tsv"),
            append: false);

        using var roots = new StreamWriter(
            path: Path.Combine(
                path1: destination,
                path2: "native-roots.tsv"),
            append: false);

        using var requirements = new StreamWriter(
            path: Path.Combine(
                path1: destination,
                path2: "requirements.tsv"),
            append: false);

        manifest.WriteLine(
            value:
            "source\trecordOffset\tprogramIndex\tcontainerSha256\tnativeSha256\tstage\twave\trootLayoutSha256\tusedResourcesSha256\tstageMetadataSha256\tthreads\tvgprs\tsgprs\tldsBytes\tcodeBytes\tstatus\tinstructions\tblocks\tsaluLowering\twaveLowering\tloweringDetail\tdetail");

        errors.WriteLine(value: "source\trecordOffset\treason");
        signatures.WriteLine(value: "containerSha256\tchunk\tbytes\tshape");

        bindings.WriteLine(
            value:
            "containerSha256\tprogramIndex\tstage\tkind\trootKind\tslot\tuserData\tregister\ttableDword\tdescriptorDwords\tstride");

        roots.WriteLine(
            value: "rootLayoutSha256\tstatus\trootIndex\tkind\ttableDword\tsgprCount\tregister\tuserData\tslot");

        ShaderCorpusEvidence.WriteRequirementsHeader(writer: requirements);
        var gate = new Lock();
        var containers = new ConcurrentDictionary<string, byte>(comparer: StringComparer.Ordinal);
        var native = new HashSet<string>(comparer: StringComparer.Ordinal);
        var nativeRootLayouts = new HashSet<string>(comparer: StringComparer.Ordinal);
        var failures = new Dictionary<string, int>(comparer: StringComparer.Ordinal);
        var histogram = new Dictionary<(Gfx10Encoding Family, int Opcode), (long Instructions, int Programs)>();
        var records = 0;
        var uniqueContainers = 0;
        var duplicate = 0;
        var programCount = 0;
        var boundaryDecoded = 0;
        var scalarLowered = 0;
        var waveLowered = 0;
        var loweringFailures = new Dictionary<string, int>(comparer: StringComparer.Ordinal);
        var failedFiles = 0;
        var visitedFiles = 0;

        void Error(
            string source,
            int offset,
            string message)
        {
            lock (gate)
            {
                errors.WriteLine(value: $"{Clean(value: source)}\t{offset:X}\t{Clean(value: message)}");
            }
        }

        void Process(
            string file,
            int offset,
            byte[]? bytes)
        {
            Interlocked.Increment(location: ref records);

            if (bytes is null)
            {
                Error(
                    source: file,
                    offset: offset,
                    message: "unpack failed");

                return;
            }

            if (!bytes
                    .AsSpan()
                    .StartsWith(value: "DXBC"u8))
            {
                return;
            }

            var hash = Hash(data: bytes);

            if (!containers.TryAdd(
                    key: hash,
                    value: 0))
            {
                Interlocked.Increment(location: ref duplicate);

                return;
            }

            if (Interlocked.Increment(location: ref uniqueContainers) > MaxContainers)
            {
                throw new InvalidDataException(message: "Shader corpus container budget exceeded.");
            }

            IReadOnlyList<NativeProgram> programs;

            try
            {
                var container = ShaderContainer.Parse(memory: bytes);
                programs = NativeProgramReader.Read(container: container);

                lock (gate)
                {
                    ShaderCorpusEvidence.WriteSignatures(
                        writer: signatures,
                        hash: hash,
                        shader: container);
                }
            }
            catch (Exception ex) when (ex is InvalidDataException
                                           or IOException
                                           or ArgumentException
                                           or OverflowException
                                           or NotSupportedException)
            {
                Error(
                    source: file,
                    offset: offset,
                    message: ex.Message);

                return;
            }

            if (programs.Count == 0)
            {
                Error(
                    source: file,
                    offset: offset,
                    message: "container has no extracted native programs");

                return;
            }

            for (var index = 0; index < programs.Count; index++)
            {
                var program = programs[index: index];
                var codeHash = Hash(data: program.Code);
                var rootLayoutHash = Hash(data: program.RootLayout);
                var usedResourcesHash = Hash(data: program.UsedResources);
                var stageMetadataHash = Hash(data: program.StageMetadata);
                Gfx10Instruction[]? instructions = null;
                var status = "boundary-decoded";
                var detail = string.Empty;
                var scalar = "not-attempted";
                var wave = "not-attempted";
                var lowerDetail = string.Empty;
                var blockCount = 0;

                try
                {
                    instructions = Gfx10ControlFlow.Decode(code: program.Code);
                    blockCount = Gfx10ControlFlow.CountBlocks(instructions: instructions);

                    if (instructions.All(
                            predicate: static instruction => instruction.Encoding is Gfx10Encoding.Sop1
                                or Gfx10Encoding.Sop2
                                or Gfx10Encoding.Sopc
                                or Gfx10Encoding.Sopp
                                or Gfx10Encoding.Sopk))
                    {
                        try
                        {
                            _ = ScalarFlowCompiler.Lower(code: program.Code);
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
                        _ = WaveRegisterCompiler.Lower(
                            code: program.Code,
                            wave64: program.Wave64,
                            vgprs: checked((int)Math.Max(
                                val1: program.VectorRegisters,
                                val2: 1U)));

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
                    native.Add(item: codeHash);

                    if (nativeRootLayouts.Add(item: rootLayoutHash))
                    {
                        ShaderCorpusEvidence.WriteRoots(
                            writer: roots,
                            rootLayoutHash: rootLayoutHash,
                            layout: program.RootLayout);
                    }

                    ShaderCorpusEvidence.WriteProgram(
                        bindings: bindings,
                        requirements: requirements,
                        hash: hash,
                        index: index,
                        program: program,
                        instructions: instructions);

                    if (instructions is not null)
                    {
                        boundaryDecoded++;

                        foreach (var group in instructions.GroupBy(
                                     keySelector: static instruction =>
                                         (instruction.Encoding, instruction.Opcode)))
                        {
                            var value = histogram.GetValueOrDefault(key: group.Key);
                            histogram[key: group.Key] = (value.Instructions + group.Count(), value.Programs + 1);
                        }
                    }
                    else
                    {
                        var reason = detail
                            .Split(
                                separator: " at 0x",
                                count: 2)[0];

                        failures[key: reason] = failures.GetValueOrDefault(key: reason) + 1;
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
                        var reason = lowerDetail
                            .Split(
                                separator: " at 0x",
                                count: 2)[0];

                        loweringFailures[key: reason] =
                            loweringFailures.GetValueOrDefault(key: reason) + 1;
                    }

                    manifest!.WriteLine(
                        value:
                        $"{Clean(value: file)}\t{offset:X}\t{index}\t{hash}\t{codeHash}\t{program.Stage}\t{(program.Wave64 ? 64 : 32)}\t"
                        + $"{rootLayoutHash}\t{usedResourcesHash}\t{stageMetadataHash}\t{(program.Threads == null ? "na" : string.Join(separator: "x", values: program.Threads))}\t"
                        + $"{program.VectorRegisters}\t{program.ScalarRegisters}\t{program.LocalBytes}\t{program.Code.Length}\t{status}\t{instructions?.Length ?? 0}\t{blockCount}\t{scalar}\t{wave}\t{Clean(value: lowerDetail)}\t{Clean(value: detail)}");
                }
            }
        }

        foreach (var file in files)
        {
            visitedFiles++;

            try
            {
                var info = new FileInfo(fileName: file);

                if (info.Length > MaxArchiveBytes)
                {
                    throw new InvalidDataException(
                        message: "Archive exceeds 512 MiB; split or extract it before census.");
                }

                var data = File.ReadAllBytes(path: file);

                if (data
                    .AsSpan()
                    .StartsWith(value: "DXBC"u8))
                {
                    Process(
                        file: file,
                        offset: 0,
                        bytes: data);
                }
                else
                {
                    // Parallelize decode, but enumerate records in one producer and enforce limits before decompression.
                    var archiveRecords = new List<Sgd5Record>();
                    long unpacked = 0;

                    foreach (var record in Sgd5.Records(file: data))
                    {
                        unpacked += record.UnpackedSize;

                        if (archiveRecords.Count == MaxRecords || unpacked > MaxDecodedBytes)
                        {
                            throw new InvalidDataException(
                                message: "Shader archive record or decompressed byte budget exceeded.");
                        }

                        archiveRecords.Add(item: record);
                    }

                    if (archiveRecords.Count == 0)
                    {
                        Error(
                            source: file,
                            offset: 0,
                            message: "no recognized SGD5 records");

                        failedFiles++;
                    }

                    Parallel.ForEach(
                        source: archiveRecords,
                        parallelOptions: new ParallelOptions { MaxDegreeOfParallelism = jobs },
                        body: record =>
                        {
                            Process(
                                file: file,
                                offset: record.Offset,
                                bytes: record.Unpack());
                        });
                }

                if (visitedFiles % ProgressInterval == 0 || visitedFiles == files.Length)
                {
                    manifest.Flush();
                    errors.Flush();
                    signatures.Flush();
                    bindings.Flush();
                    requirements.Flush();

                    output.WriteLine(
                        value: $"Census: files={visitedFiles}/{files.Length}; unique containers={uniqueContainers}; "
                        + $"programs={programCount}; boundaryDecoded={boundaryDecoded}.");
                }
            }
            catch (Exception ex) when (ex is InvalidDataException
                                           or IOException
                                           or UnauthorizedAccessException
                                           or ArgumentException
                                           or AggregateException)
            {
                Error(
                    source: file,
                    offset: 0,
                    message: ex.Message);

                failedFiles++;
            }
        }

        using (var counts = new StreamWriter(
                   path: Path.Combine(
                       path1: destination,
                       path2: "opcodes.tsv"),
                   append: false))
        {
            counts.WriteLine(value: "encoding\topcode\toccurrences\tprograms");

            foreach (var entry in histogram
                         .OrderByDescending(keySelector: static item => item.Value.Programs)
                         .ThenBy(keySelector: static item => item.Key.Family)
                         .ThenBy(keySelector: static item => item.Key.Opcode))
            {
                counts.WriteLine(
                    value:
                    $"{entry.Key.Family}\t0x{entry.Key.Opcode:X}\t{entry.Value.Instructions}\t{entry.Value.Programs}");
            }
        }

        using (var refusal = new StreamWriter(
                   path: Path.Combine(
                       path1: destination,
                       path2: "decode-refusals.tsv"),
                   append: false))
        {
            refusal.WriteLine(value: "reason\tprograms");

            foreach (var entry in failures.OrderByDescending(keySelector: static item => item.Value))
            {
                refusal.WriteLine(value: $"{Clean(value: entry.Key)}\t{entry.Value}");
            }
        }

        using (var refusal = new StreamWriter(
                   path: Path.Combine(
                       path1: destination,
                       path2: "lowering-refusals.tsv"),
                   append: false))
        {
            refusal.WriteLine(value: "reason\tprograms");

            foreach (var entry in loweringFailures.OrderByDescending(keySelector: static item => item.Value))
            {
                refusal.WriteLine(value: $"{Clean(value: entry.Key)}\t{entry.Value}");
            }
        }

        PipelineCorpusEvidence.WriteIfAvailable(
            input: input,
            output: destination);

        var summary = $"records={records}; duplicateContainers={duplicate}; uniqueContainers={uniqueContainers}; "
            + $"nativePrograms={programCount}; uniqueNativeBodies={native.Count}; nativeRootLayouts={nativeRootLayouts.Count}; boundaryDecoded={boundaryDecoded}; "
            + $"scalarRegisterHlsl={scalarLowered}; waveRegisterHlsl={waveLowered}; failedFiles={failedFiles}; hostStageTranslated=not-measured; PSOs=not-measured";

        File.WriteAllText(
            path: Path.Combine(
                path1: destination,
                path2: "summary.txt"),
            contents: summary + Environment.NewLine);

        output.WriteLine(value: summary);

        return failedFiles == 0 && programCount != 0
            ? 0
            : 1;
    }

    private static bool IsShaderFile(
        string file)
    {
        return Path
            .GetExtension(path: file)
            .ToLowerInvariant() is ".sgd" or ".sgd5" or ".cdxil" or ".dxbc" or ".dxil";
    }

    private static string Hash(
        ReadOnlySpan<byte> data)
    {
        return Convert.ToHexString(inArray: SHA256.HashData(source: data));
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
