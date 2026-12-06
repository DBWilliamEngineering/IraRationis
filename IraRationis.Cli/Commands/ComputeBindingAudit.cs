// /*
//  * @file ComputeBindingAudit.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Cli\Commands\ComputeBindingAudit.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

/*
 * @file ComputeBindingAudit.cs
 * @description Audits captured compute shader and root pairs using the runtime binding planner.
 * @author Damon William
 * @date 2026-12-04
 */

using System.Globalization;
using System.Security.Cryptography;
using IraRationis.Graphics.RootSignatures;
using IraRationis.Graphics.RootSignatures.Models;

namespace IraRationis.Cli.Commands;

internal static class ComputeBindingAudit
{
    private const string InventoryHeader = "stage\tcontainerSha256\trootSha256\t";

    private const string ComputeStagePrefix = "compute\t";

    private const int MaximumManifests = 16;

    private const int MaximumManifestBytes = 32 * 1024 * 1024;

    private const int MaximumRows = 100_000;

    private const int MaximumShaderBytes = 8 * 1024 * 1024;

    private const int MaximumRootBytes = 256 * 1024;

    private const int Sha256HexLength = 64;

    internal static int Run(
        string input,
        string destination,
        TextWriter output)
    {
        var manifests = Directory
            .EnumerateFiles(
                path: input,
                searchPattern: "manifest*.tsv")
            .Take(count: MaximumManifests + 1)
            .ToArray();

        if (manifests.Length is 0 or > MaximumManifests)
        {
            throw new InvalidDataException(message: "Compute audit needs a bounded pipeline inventory manifest.");
        }

        using var routes = new StreamWriter(
            path: Path.Combine(
                path1: destination,
                path2: "compute-routes.tsv"));

        using var coverage = new StreamWriter(
            path: Path.Combine(
                path1: destination,
                path2: "compute-pairs.tsv"));

        using var workgroups = new StreamWriter(
            path: Path.Combine(
                path1: destination,
                path2: "compute-workgroups.tsv"));

        routes.WriteLine(
            value:
            "shader\troot\tform\ttype\tshape\tregister\tspace\tguestSlot\tguestByteOffset\thostBinding\thostParameter\thostIndex\tconstantWords\tshapeOrStride\tresourceFlags");

        coverage.WriteLine(value: "shader\troot\tstatus\troutes\tmissingHostBindings\treason");
        ComputeWorkgroupAudit.WriteHeader(output: workgroups);

        var seen = new HashSet<(string Shader, string Root)>();
        var resolved = 0;
        var needsHostLayout = 0;
        var rowCount = 0;

        foreach (var manifest in manifests)
        {
            using var stream = File.OpenRead(path: manifest);

            if (stream.Length > MaximumManifestBytes)
            {
                throw new InvalidDataException(message: "Pipeline inventory manifest exceeds the audit budget.");
            }

            using var entries = new StreamReader(stream: stream);

            if (entries
                    .ReadLine()
                    ?.StartsWith(
                        value: InventoryHeader,
                        comparisonType: StringComparison.Ordinal)
                != true)
            {
                throw new InvalidDataException(message: "Unrecognized pipeline inventory manifest header.");
            }

            while (entries.ReadLine() is { } line)
            {
                if (++rowCount > MaximumRows)
                {
                    throw new InvalidDataException(message: "Pipeline inventory row budget exceeded.");
                }

                if (!line.StartsWith(
                        value: ComputeStagePrefix,
                        comparisonType: StringComparison.Ordinal))
                {
                    continue;
                }

                var columns = line.Split(
                    separator: '\t',
                    count: 4);

                if (columns.Length < 3
                    || !IsHash(text: columns[1])
                    || !(columns[2] == "none" || IsHash(text: columns[2])))
                {
                    throw new InvalidDataException(message: $"Malformed compute inventory identity at row {rowCount}.");
                }

                var identity = (Shader: columns[1]
                    .ToUpperInvariant(), Root: columns[2]
                    .ToUpperInvariant());

                if (!seen.Add(item: identity))
                {
                    continue;
                }

                switch (AuditPair(
                            input: input,
                            shaderHash: identity.Shader,
                            rootHash: identity.Root,
                            routes: routes,
                            coverage: coverage,
                            workgroups: workgroups))
                {
                    case 0:

                        resolved++;

                        break;

                    case > 0:

                        needsHostLayout++;

                        break;
                }
            }
        }

        var refused = seen.Count - resolved - needsHostLayout;

        output.WriteLine(
            value: $"[shader-bindings] computePairs={seen.Count}; capturedLayout={resolved}; "
            + $"needsHostLayout={needsHostLayout}; refused={refused}. Binding layout only.");

        return seen.Count > 0 && resolved == seen.Count
            ? 0
            : 1;
    }

    private static int AuditPair(
        string input,
        string shaderHash,
        string rootHash,
        TextWriter routes,
        TextWriter coverage,
        TextWriter workgroups)
    {
        var referenceReported = false;

        try
        {
            if (rootHash == "NONE")
            {
                throw new InvalidDataException(message: "No serialized root captured.");
            }

            var shader = ReadBlob(
                directory: input,
                hash: shaderHash,
                extension: ".cdxil",
                maximumBytes: MaximumShaderBytes);

            var root = ReadBlob(
                directory: input,
                hash: rootHash,
                extension: ".root.bin",
                maximumBytes: MaximumRootBytes);

            ComputeWorkgroupAudit.Write(
                output: workgroups,
                shader: shaderHash,
                root: rootHash,
                container: shader);

            referenceReported = true;

            var bindings = ComputeBindingPlan.Read(
                shader: shader,
                root: root);

            var missing = 0;

            foreach (var route in bindings)
            {
                WriteRoute(
                    output: routes,
                    shaderHash: shaderHash,
                    rootHash: rootHash,
                    route: route);

                missing += route.HasCapturedHostBinding
                    ? 0
                    : 1;
            }

            var status = missing == 0
                ? "captured-layout"
                : "needs-host-layout";

            coverage.WriteLine(value: $"{shaderHash}\t{rootHash}\t{status}\t{bindings.Length}\t{missing}\t");

            return missing;
        }
        catch (Exception exception) when (exception is IOException
                                              or InvalidDataException
                                              or NotSupportedException
                                              or UnauthorizedAccessException
                                              or ArgumentException
                                              or OverflowException)
        {
            var reason = exception
                .Message.Replace(
                    oldChar: '\t',
                    newChar: ' ')
                .Replace(
                    oldChar: '\r',
                    newChar: ' ')
                .Replace(
                    oldChar: '\n',
                    newChar: ' ');

            if (!referenceReported)
            {
                ComputeWorkgroupAudit.WriteInputRefusal(
                    output: workgroups,
                    shader: shaderHash,
                    root: rootHash,
                    reason: reason);
            }

            coverage.WriteLine(value: $"{shaderHash}\t{rootHash}\trefused\t0\t\t{reason}");

            return -1;
        }
    }

    private static void WriteRoute(
        TextWriter output,
        string shaderHash,
        string rootHash,
        ComputeResourceRoute route)
    {
        var declaration = route.Declaration;
        var guest = route.Guest;

        var guestByteOffset = guest.TryGetTableByteOffset(offset: out var offset)
            ? offset.ToString(provider: CultureInfo.InvariantCulture)
            : string.Empty;

        output.WriteLine(
            value: $"{shaderHash}\t{rootHash}\t{route.Form}\t{declaration.Type}\t{declaration.Shape}\t"
            + $"{guest.Register}\t{declaration.Space}\t{guest.Slot}\t{guestByteOffset}\t{route.HasCapturedHostBinding}\t"
            + $"{route.HostParameter}\t{route.HostDescriptorIndex}\t{route.ConstantWords}\t{guest.ShapeOrStride}\t{declaration.Flags}");
    }

    private static byte[] ReadBlob(
        string directory,
        string hash,
        string extension,
        int maximumBytes)
    {
        using var stream = File.OpenRead(
            path: Path.Combine(
                path1: directory,
                path2: hash + extension));

        if (stream.Length is < 32 || stream.Length > maximumBytes)
        {
            throw new InvalidDataException(message: $"Invalid extent for {hash}{extension}.");
        }

        var bytes = GC.AllocateUninitializedArray<byte>(length: (int)stream.Length);
        stream.ReadExactly(buffer: bytes);

        if (!string.Equals(
                a: Convert.ToHexString(inArray: SHA256.HashData(source: bytes)),
                b: hash,
                comparisonType: StringComparison.Ordinal))
        {
            throw new InvalidDataException(message: $"Digest mismatch for {hash}{extension}.");
        }

        return bytes;
    }

    private static bool IsHash(
        string text)
    {
        return text.Length == Sha256HexLength
            && text
                .AsSpan()
                .IndexOfAnyExcept(values: "0123456789ABCDEFabcdef")
            < 0;
    }
}
