/*
 * @file PipelineInventory.cs
 * @description Records the guest shader programs, serialized root layouts, and translation capabilities seen by IRX.
 * @author Damon William
 * @date 2026-11-29
 * @details Deduplicates captured blobs by content and bounds the inventory's file count and total byte size.
 */

using System.Globalization;
using System.Security.Cryptography;
using IraRationis.Shaders.Compute;
using IraRationis.Shaders.Containers;
using IraRationis.Shaders.Native;
using IraRationis.Shaders.Raster;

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

                IReadOnlyList<NativeProgram> programs = [];

                try
                {
                    programs = NativeProgramReader.Read(ShaderContainer.Parse(bytes));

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

                var capability =
                    ClassifyInventoriedShader(kind, hash, rootHash, signature, programs);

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

    private static string ClassifyInventoriedShader(string kind, string hash, string rootHash, ReadOnlySpan<byte> root,
        IReadOnlyList<NativeProgram> programs)
    {
        if (kind == "compute")
        {
            if (programs is [var program] && NativeBufferStoreCompiler.TryDecode(program, out var store) &&
                MatchesBufferStoreRoot(store, root))
            {
                if (store.Strided)
                {
                    return "native-strided-buffer-store";
                }

                return store.Typed ? "native-typed-buffer-store" : "native-raw-buffer-store";
            }

            switch (rootHash)
            {
                case HeapRelocationProgram.RootHash
                    when HeapRelocationProgram.IsSupportedContainer(hash):

                    return "heap-relocation-workgroup";

                case HeapCompactionProgram.RootHash
                    when HeapCompactionProgram.IsSupportedContainer(hash):

                    return "heap-compaction-workgroup";
            }

            if (RawBufferCoalescingCompiler.IsSupportedContainer(hash)
                && rootHash == RawBufferCoalescingCompiler.RootHash)
            {
                return "raw-buffer-coalescing";
            }

            if (rootHash == CapturedBlockEncoderCompiler.RootHash)
            {
                switch (hash)
                {
                    case Bc7BlockEncoderCompiler.ContainerHash:
                        return "block-encoder-bc7";

                    case CapturedBlockEncoderCompiler.ContainerHash:
                        return "block-encoder-bc3-experimental";
                }

                if (NativeBlockProgramCompiler.IsSupportedContainer(hash))
                {
                    return "block-encoder-native-experimental";
                }
            }

            if (rootHash == RegionSampleCompiler.RootHash && RegionSampleCompiler.IsSupportedContainer(hash))
            {
                // Candidate identity is not proof of live descriptors, residency or GPU execution.
                return "hdr-region-candidate";
            }

            if (IdentityImageCopyCompiler.MatchesPrograms(programs))
            {
                return "identity-image-copy";
            }

            var levels = WaveMipReductionCompiler.GetLevelCount(hash);

            return levels != 0 ? $"wave-mip-{levels}" : "not-classified";
        }

        const string decorationMeshRoot = "75707212924D6D43E9CA4C9A865ED8543B69B67148BADD55C2D2F3C16F5D0EC6";

        if (rootHash == decorationMeshRoot)
        {
            if (kind == "graphics-24" && hash == CapturedMeshHash)
            {
                return "mesh-projection-diagnostic-candidate";
            }

            if (kind == "graphics-2" && hash == CapturedMeshPixelHash)
            {
                return "mesh-material-diagnostic-candidate";
            }
        }

        if (rootHash == LightingLookupCompiler.RootHash)
        {
            if (kind == "graphics-1" && hash == LightingLookupCompiler.VertexHash)
            {
                return "lighting-lookup-vertex";
            }

            if (kind == "graphics-2" && LightingLookupCompiler.FindPixelProgram(hash) != null)
            {
                return "lighting-lookup-pixel";
            }
        }

        return "not-classified";
    }

    private static void WriteInventoryBlob(string hash, string extension, ReadOnlySpan<byte> bytes)
    {
        if (!InventoryBlobs.Add(hash + extension))
        {
            return;
        }

        File.WriteAllBytes(Path.Combine(PipelineInventoryDirectory!, hash + extension), bytes.ToArray());

        _inventoryBytes += bytes.Length;
    }

    private static void StopPipelineInventory(string reason)
    {
        _inventoryStopped = true;

        Console.Error.WriteLine($"[graphics] IRX-GFX-R19 INVENTORY STOPPED: {reason}; " +
                                $"shaderStages={InventoriedShaders.Count}; bytes={_inventoryBytes}.");
    }
}
