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

    internal static int Run(string input, string destination, TextWriter output)
    {
        var manifests = Directory.EnumerateFiles(input, "manifest*.tsv").Take(MaximumManifests + 1).ToArray();

        if (manifests.Length is 0 or > MaximumManifests)
        {
            throw new InvalidDataException("Compute audit needs a bounded pipeline inventory manifest.");
        }

        using var routes = new StreamWriter(Path.Combine(destination, "compute-routes.tsv"));
        using var coverage = new StreamWriter(Path.Combine(destination, "compute-pairs.tsv"));
        using var workgroups = new StreamWriter(Path.Combine(destination, "compute-workgroups.tsv"));
        routes.WriteLine("shader\troot\tform\ttype\tshape\tregister\tspace\tguestSlot\tguestByteOffset\thostBinding\thostParameter\thostIndex\tconstantWords\tshapeOrStride\tresourceFlags");
        coverage.WriteLine("shader\troot\tstatus\troutes\tmissingHostBindings\treason");
        ComputeWorkgroupAudit.WriteHeader(workgroups);

        var seen = new HashSet<(string Shader, string Root)>();
        var resolved = 0;
        var needsHostLayout = 0;
        var rowCount = 0;

        foreach (var manifest in manifests)
        {
            using var stream = File.OpenRead(manifest);

            if (stream.Length > MaximumManifestBytes)
            {
                throw new InvalidDataException("Pipeline inventory manifest exceeds the audit budget.");
            }

            using var entries = new StreamReader(stream);

            if (entries.ReadLine()?.StartsWith(InventoryHeader, StringComparison.Ordinal) != true)
            {
                throw new InvalidDataException("Unrecognized pipeline inventory manifest header.");
            }

            while (entries.ReadLine() is { } line)
            {
                if (++rowCount > MaximumRows)
                {
                    throw new InvalidDataException("Pipeline inventory row budget exceeded.");
                }

                if (!line.StartsWith(ComputeStagePrefix, StringComparison.Ordinal))
                {
                    continue;
                }

                var columns = line.Split('\t', 4);

                if (columns.Length < 3 || !IsHash(columns[1]) || !(columns[2] == "none" || IsHash(columns[2])))
                {
                    throw new InvalidDataException($"Malformed compute inventory identity at row {rowCount}.");
                }

                var identity = (Shader: columns[1].ToUpperInvariant(), Root: columns[2].ToUpperInvariant());

                if (!seen.Add(identity))
                {
                    continue;
                }

                switch (AuditPair(input, identity.Shader, identity.Root, routes, coverage, workgroups))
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
        output.WriteLine($"[shader-bindings] computePairs={seen.Count}; capturedLayout={resolved}; " +
                         $"needsHostLayout={needsHostLayout}; refused={refused}. Binding layout only.");

        return seen.Count > 0 && resolved == seen.Count ? 0 : 1;
    }

    private static int AuditPair(string input, string shaderHash, string rootHash, TextWriter routes,
        TextWriter coverage, TextWriter workgroups)
    {
        var referenceReported = false;
        try
        {
            if (rootHash == "NONE")
            {
                throw new InvalidDataException("No serialized root captured.");
            }

            var shader = ReadBlob(input, shaderHash, ".cdxil", MaximumShaderBytes);
            var root = ReadBlob(input, rootHash, ".root.bin", MaximumRootBytes);
            ComputeWorkgroupAudit.Write(workgroups, shaderHash, rootHash, shader);
            referenceReported = true;
            var bindings = ComputeBindingPlan.Read(shader, root);

            var missing = 0;

            foreach (var route in bindings)
            {
                WriteRoute(routes, shaderHash, rootHash, route);
                missing += route.HasCapturedHostBinding ? 0 : 1;
            }

            var status = missing == 0 ? "captured-layout" : "needs-host-layout";
            coverage.WriteLine($"{shaderHash}\t{rootHash}\t{status}\t{bindings.Length}\t{missing}\t");

            return missing;
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or NotSupportedException
                                          or UnauthorizedAccessException or ArgumentException or OverflowException)
        {
            var reason = exception.Message.Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ');
            if (!referenceReported)
            {
                ComputeWorkgroupAudit.WriteInputRefusal(workgroups, shaderHash, rootHash, reason);
            }

            coverage.WriteLine($"{shaderHash}\t{rootHash}\trefused\t0\t\t{reason}");

            return -1;
        }
    }

    private static void WriteRoute(TextWriter output, string shaderHash, string rootHash, ComputeResourceRoute route)
    {
        var declaration = route.Declaration;
        var guest = route.Guest;
        var guestByteOffset = guest.TryGetTableByteOffset(out var offset) ? offset.ToString(CultureInfo.InvariantCulture) : "";

        output.WriteLine($"{shaderHash}\t{rootHash}\t{route.Form}\t{declaration.Type}\t{declaration.Shape}\t" +
                         $"{guest.Register}\t{declaration.Space}\t{guest.Slot}\t{guestByteOffset}\t{route.HasCapturedHostBinding}\t" +
                         $"{route.HostParameter}\t{route.HostDescriptorIndex}\t{route.ConstantWords}\t{guest.ShapeOrStride}\t{declaration.Flags}");
    }

    private static byte[] ReadBlob(string directory, string hash, string extension, int maximumBytes)
    {
        using var stream = File.OpenRead(Path.Combine(directory, hash + extension));

        if (stream.Length is < 32 || stream.Length > maximumBytes)
        {
            throw new InvalidDataException($"Invalid extent for {hash}{extension}.");
        }

        var bytes = GC.AllocateUninitializedArray<byte>((int)stream.Length);
        stream.ReadExactly(bytes);

        if (!string.Equals(Convert.ToHexString(SHA256.HashData(bytes)), hash, StringComparison.Ordinal))
        {
            throw new InvalidDataException($"Digest mismatch for {hash}{extension}.");
        }

        return bytes;
    }

    private static bool IsHash(string text)
    {
        return text.Length == Sha256HexLength && text.AsSpan().IndexOfAnyExcept("0123456789ABCDEFabcdef") < 0;
    }
}
