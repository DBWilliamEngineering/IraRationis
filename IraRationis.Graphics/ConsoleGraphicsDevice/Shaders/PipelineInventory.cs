// SPDX-License-Identifier: GPL-3.0-or-later

using System.Globalization;
using System.Security.Cryptography;
using IraRationis.Shaders.Compute;
using IraRationis.Shaders.Containers;
using IraRationis.Shaders.Native;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static partial class ConsoleGraphicsDevice
{
    private const int MaximumInventoryShaders = 32768;
    private const long MaximumInventoryBytes = 512L * 1024 * 1024;
    private static readonly Lock PipelineInventoryGate = new();
    private static readonly HashSet<(string Kind, string Hash, string RootHash)> InventoriedShaders = new();
    private static readonly HashSet<string> InventoryBlobs = new(StringComparer.Ordinal);
    private static readonly string? PipelineInventoryDirectory = GetPipelineInventoryDirectory();
    private static long _inventoryBytes;
    private static bool _inventoryStopped;

    private static string? GetPipelineInventoryDirectory()
    {
        var explicitPath = Environment.GetEnvironmentVariable("IRX_PIPELINE_INVENTORY_DIR");
        var capturePath = Environment.GetEnvironmentVariable("IRX_COMPUTE_CAPTURE_DIR");

        return explicitPath == "1" && !string.IsNullOrWhiteSpace(capturePath)
            ? Path.Combine(capturePath, "pipeline-inventory")
            : string.IsNullOrWhiteSpace(explicitPath) || explicitPath == "1"
                ? null
                : explicitPath;
    }

    private static void InventoryPipelineShader(string kind, string hash, byte[] bytes, nint root)
    {
        if (PipelineInventoryDirectory == null)
        {
            return;
        }

        lock (PipelineInventoryGate)
        {
            if (_inventoryStopped)
            {
                return;
            }

            try
            {
                if (InventoriedShaders.Count >= MaximumInventoryShaders)
                {
                    StopPipelineInventory("unique shader-stage budget reached");

                    return;
                }

                Directory.CreateDirectory(PipelineInventoryDirectory);
                var signature = IsRootSignature(root) ? RootSignatureBlob(root) : ReadOnlySpan<byte>.Empty;
                var rootHash = signature.IsEmpty ? "none" : Convert.ToHexString(SHA256.HashData(signature));

                if (InventoriedShaders.Contains((kind, hash, rootHash)))
                {
                    return;
                }

                var needed = (InventoryBlobs.Contains(hash + ".cdxil") ? 0L : bytes.LongLength) +
                             (rootHash == "none" || InventoryBlobs.Contains(rootHash + ".root.bin")
                                 ? 0L
                                 : signature.Length);

                if (needed > MaximumInventoryBytes - _inventoryBytes)
                {
                    StopPipelineInventory("binary capture budget reached");

                    return;
                }

                WriteInventoryBlob(hash, ".cdxil", bytes);

                if (rootHash != "none")
                {
                    WriteInventoryBlob(rootHash, ".root.bin", signature);
                }

                // A distinct root signature is a distinct binding contract.
                var detail = "unparsed";

                try
                {
                    var programs = NativeProgramReader.Read(ShaderContainer.Parse(bytes));
                    detail = string.Join(";", programs.Select(p =>
                        $"{p.Stage}:wave{(p.Wave64 ? 64 : 32)}:code{p.Code.Length}:resources{p.UsedResources.Length / 20}:"
                        +
                        $"threads{(p.Threads == null ? "na" : string.Join("x", p.Threads))}:" +
                        Convert.ToHexString(SHA256.HashData(p.Code))));
                }
                catch (Exception exception) when (exception is InvalidDataException or ArgumentException or
                                                      NotSupportedException or IOException or OverflowException)
                {
                    detail = "parse-refused:" + exception.GetType().Name;
                }

                var levels = kind == "compute" ? WaveMipReductionCompiler.GetLevelCount(hash) : 0;
                var capability = kind == "compute" && IdentityImageCopyCompiler.Matches(bytes)
                    ? "identity-image-copy"
                    : levels != 0
                        ? $"wave-mip-{levels}"
                        : "not-classified";
                var manifest = Path.Combine(PipelineInventoryDirectory, "manifest-r24.tsv");

                if (!File.Exists(manifest))
                {
                    File.AppendAllText(manifest,
                        "stage\tcontainerSha256\trootSha256\tbytes\tnativePrograms\tcapability\n");
                }

                File.AppendAllText(manifest, string.Create(CultureInfo.InvariantCulture,
                    $"{kind}\t{hash}\t{rootHash}\t{bytes.Length}\t{detail}\t{capability}\n"));
                InventoriedShaders.Add((kind, hash, rootHash));
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or
                                                  ArgumentException or NotSupportedException or OutOfMemoryException
                                                  or OverflowException)
            {
                StopPipelineInventory(exception.GetType().Name);
            }
        }
    }

    private static void WriteInventoryBlob(string hash, string extension, ReadOnlySpan<byte> bytes)
    {
        if (InventoryBlobs.Add(hash + extension))
        {
            File.WriteAllBytes(Path.Combine(PipelineInventoryDirectory!, hash + extension), bytes.ToArray());
            _inventoryBytes += bytes.Length;
        }
    }

    private static void StopPipelineInventory(string reason)
    {
        _inventoryStopped = true;
        Console.Error.WriteLine($"[graphics] IRX-GFX-R19 INVENTORY STOPPED: {reason}; " +
                                $"shaderStages={InventoriedShaders.Count}; bytes={_inventoryBytes}.");
    }
}
