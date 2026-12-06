// /*
//  * @file ShaderBindingsCommand.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Cli\Commands\ShaderBindingsCommand.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

using System.Security.Cryptography;
using IraRationis.Shaders.Containers;
using IraRationis.Shaders.Native;

namespace IraRationis.Cli.Commands;

internal static class ShaderBindingsCommand
{
    internal static int Execute(
        string[] args,
        TextWriter output)
    {
        var computeRoutes = args is ["--compute-routes", var _, var _];

        if (computeRoutes)
        {
            args = args[1..];
        }

        if (args.Length != 2)
        {
            output.WriteLine(
                value:
                "Usage: irx shader-bindings [--compute-routes] <pipeline-inventory-directory> <report-directory>");

            return 2;
        }

        var input = Path.GetFullPath(path: args[0]);
        var destination = Path.GetFullPath(path: args[1]);

        if (Directory.Exists(
                path: Path.Combine(
                    path1: input,
                    path2: "pipeline-inventory")))
        {
            input = Path.Combine(
                path1: input,
                path2: "pipeline-inventory");
        }

        if (!Directory.Exists(path: input))
        {
            throw new DirectoryNotFoundException(message: input);
        }

        Directory.CreateDirectory(path: destination);

        if (computeRoutes)
        {
            return ComputeBindingAudit.Run(
                input: input,
                destination: destination,
                output: output);
        }

        using var rows = new StreamWriter(
            path: Path.Combine(
                path1: destination,
                path2: "bindings.tsv"),
            append: false);

        using var errors = new StreamWriter(
            path: Path.Combine(
                path1: destination,
                path2: "errors.tsv"),
            append: false);

        rows.WriteLine(
            value:
            "containerSha256\tprogram\tstage\twave\tkind\trootKind\tslot\tuserData\tregister\ttableDword\tshapeOrStride\tdescriptorDwords");

        errors.WriteLine(value: "file\treason");
        var files = 0;
        var programs = 0;
        var resources = 0;
        var refused = 0;

        foreach (var path in Directory.EnumerateFiles(
                     path: input,
                     searchPattern: "*.cdxil",
                     searchOption: SearchOption.TopDirectoryOnly))
        {
            if (++files > 100000)
            {
                throw new InvalidDataException(message: "Binding inventory file budget exceeded.");
            }

            try
            {
                if (new FileInfo(fileName: path).Length is < 32 or > 64L * 1024 * 1024)
                {
                    throw new InvalidDataException(message: "Container extent refused.");
                }

                var bytes = File.ReadAllBytes(path: path);
                var hash = Convert.ToHexString(inArray: SHA256.HashData(source: bytes));
                var stages = NativeProgramReader.Read(container: ShaderContainer.Parse(memory: bytes));

                if (stages.Count == 0)
                {
                    throw new InvalidDataException(message: "No native programs in container.");
                }

                for (var index = 0; index < stages.Count; index++)
                {
                    var program = stages[index: index];
                    var bindings = NativeBindingMetadata.ReadArchiveResources(table: program.UsedResources);

                    if (resources > 5_000_000 - bindings.Length)
                    {
                        throw new InvalidOperationException(message: "Binding inventory row budget exceeded.");
                    }

                    programs++;

                    foreach (var binding in bindings)
                    {
                        rows.WriteLine(
                            value: $"{hash}\t{index}\t{program.Stage}\t{(program.Wave64 ? 64 : 32)}\t"
                            + $"{binding.Kind}\t{binding.RootKind}\t{binding.Slot}\t{binding.UserData}\t{binding.Register}\t"
                            + $"{binding.TableDword}\t{binding.ShapeOrStride}\t{binding.DescriptorDwords}");
                    }

                    resources += bindings.Length;
                }
            }
            catch (Exception exception) when (exception is IOException
                                                  or InvalidDataException
                                                  or NotSupportedException
                                                  or ArgumentException)
            {
                refused++;

                errors.WriteLine(
                    value:
                    $"{Path.GetFileName(path: path)}\t{exception.Message.Replace(oldChar: '\t', newChar: ' ').Replace(oldChar: '\r', newChar: ' ').Replace(oldChar: '\n', newChar: ' ')}");
            }
        }

        output.WriteLine(
            value:
            $"[shader-bindings] files={files}; programs={programs}; bindings={resources}; refused={refused}; decoded metadata only.");

        var cached = Path.Combine(
            path1: Path.GetDirectoryName(path: input) ?? input,
            path2: "pipeline-cache");

        if (Directory.Exists(path: cached))
        {
            refused += AuditCachedStages(
                input: cached,
                destination: destination,
                output: output);
        }

        return refused == 0
            ? 0
            : 1;
    }

    private static int AuditCachedStages(
        string input,
        string destination,
        TextWriter output)
    {
        using var rows = new StreamWriter(
            path: Path.Combine(
                path1: destination,
                path2: "cached-bindings.tsv"),
            append: false);

        using var errors = new StreamWriter(
            path: Path.Combine(
                path1: destination,
                path2: "cached-errors.tsv"),
            append: false);

        rows.WriteLine(
            value:
            "capture\tstageFile\tcodeSha256\tmetadataSha256\tkind\trootKind\tslot\tuserData\tregister\ttableDword\tshapeOrStride\tdescriptorDwords");

        errors.WriteLine(value: "capture\tstageFile\treason");
        var count = 0;
        var refused = 0;

        foreach (var directory in Directory.EnumerateDirectories(path: input))
        {
            var capture = Path.GetFileName(path: directory);

            if (!capture.StartsWith(
                    value: "graphics-",
                    comparisonType: StringComparison.Ordinal)
                && !capture.StartsWith(
                    value: "compute-",
                    comparisonType: StringComparison.Ordinal))
            {
                continue;
            }

            foreach (var path in Directory.EnumerateFiles(
                         path: directory,
                         searchPattern: "*-metadata.bin"))
            {
                if (++count > 32768)
                {
                    throw new InvalidDataException(message: "Cached stage inventory budget exceeded.");
                }

                var name = Path.GetFileName(path: path);

                var code = Path.Combine(
                    path1: directory,
                    path2: name[..(name.Length - "-metadata.bin".Length)] + "-code.bin");

                try
                {
                    if (new FileInfo(fileName: path).Length is < 16 or > 4 * 1024 * 1024
                        || new FileInfo(fileName: code).Length is < 4 or > 16 * 1024 * 1024)
                    {
                        throw new InvalidDataException(message: "Cached stage extent refused.");
                    }

                    var metadata = File.ReadAllBytes(path: path);
                    var nativeCode = File.ReadAllBytes(path: code);

                    var bindings = NativeBindingMetadata.ReadCachedResources(
                        metadata: metadata,
                        codeBytes: nativeCode.Length);

                    var codeHash = Convert.ToHexString(inArray: SHA256.HashData(source: nativeCode));
                    var metadataHash = Convert.ToHexString(inArray: SHA256.HashData(source: metadata));

                    foreach (var binding in bindings)
                    {
                        rows.WriteLine(
                            value: $"{capture}\t{name}\t{codeHash}\t{metadataHash}\t"
                            + $"{binding.Kind}\t{binding.RootKind}\t{binding.Slot}\t{binding.UserData}\t{binding.Register}\t"
                            + $"{binding.TableDword}\t{binding.ShapeOrStride}\t{binding.DescriptorDwords}");
                    }
                }
                catch (Exception exception) when (exception is IOException
                                                      or InvalidDataException
                                                      or NotSupportedException
                                                      or ArgumentException)
                {
                    refused++;

                    errors.WriteLine(
                        value:
                        $"{capture}\t{name}\t{exception.Message.Replace(oldChar: '\t', newChar: ' ').Replace(oldChar: '\r', newChar: ' ').Replace(oldChar: '\n', newChar: ' ')}");
                }
            }
        }

        output.WriteLine(
            value: $"[shader-bindings] cachedStages={count}; decoded={count - refused}; refused={refused}.");

        return refused;
    }
}
