// /*
//  * @file ProducerPipelineCapture.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Diagnostics\ProducerPipelineCapture.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

using System.Buffers.Binary;
using System.Security.Cryptography;
using IraRationis.Graphics.Shaders;
using IraRationis.Graphics.Shaders.Models;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private const int MaximumProducerCaptures = 32;

    private const long MaximumProducerCandidates = 4096;

    private static readonly Lock ProducerCaptureGate = new();

    private static readonly HashSet<string> CapturedProducerIdentities = new(comparer: StringComparer.Ordinal);

    private static int _producerCaptureCount;

    private static long _producerCandidateCount;

    private static string? ReserveProducerCandidate(
        ReadOnlySpan<CachedPipelineRange> ranges,
        ulong root)
    {
        if (Volatile.Read(location: ref _producerCaptureCount) >= MaximumProducerCaptures
            || Interlocked.Read(location: ref _producerCandidateCount) >= MaximumProducerCandidates
            || !IsRootSignature(value: (nint)root))
        {
            return null;
        }

        var output = ranges[index: CachedPipelineDescriptorReader.OutputRangeIndex];

        if (output.ByteCount is < 80 or > 16384)
        {
            return null;
        }

        Span<byte> outputBytes = stackalloc byte[output.ByteCount];

        if (!TryReadGuestMemory(
                address: output.Address,
                destination: outputBytes)
            || !CachedGraphicsOutputReader.TryRead(
                metadata: outputBytes,
                layout: out var layout)
            || layout.DepthFormat != 20
            || layout.SampleCount != 1)
        {
            return null;
        }

        var targets = layout.RenderTargetFormats.Span;

        // Depth-only, or potentially relevant color/depth passes. Actual producer identity
        // still depends on the stage code and state, not just the target formats.
        if (!targets.IsEmpty && !targets.Contains(value: (byte)28))
        {
            return null;
        }

        if (Interlocked.Increment(location: ref _producerCandidateCount) > MaximumProducerCandidates)
        {
            return null;
        }

        var rootBytes = RootSignatureBlob(value: (nint)root);

        if (rootBytes.IsEmpty || rootBytes.Length > CachedPipelineSampleBudget)
        {
            return null;
        }

        var total = rootBytes.Length;

        foreach (var range in ranges)
        {
            if (range.ByteCount > CachedPipelineSampleBudget - total)
            {
                return null;
            }

            total += range.ByteCount;
        }

        // Hash field boundaries and all content, excluding guest addresses. This prevents
        // allocator movement or differently split stage bytes from aliasing the capture key.
        using var hash = IncrementalHash.CreateHash(hashAlgorithm: HashAlgorithmName.SHA256);
        Span<byte> length = stackalloc byte[4];

        BinaryPrimitives.WriteInt32LittleEndian(
            destination: length,
            value: rootBytes.Length);

        hash.AppendData(data: length);
        hash.AppendData(data: rootBytes);

        foreach (var range in ranges)
        {
            BinaryPrimitives.WriteInt32LittleEndian(
                destination: length,
                value: range.ByteCount);

            hash.AppendData(data: length);

            if (range.ByteCount == 0)
            {
                continue;
            }

            var bytes = new byte[range.ByteCount];

            if (!TryReadGuestMemory(
                    address: range.Address,
                    destination: bytes))
            {
                return null;
            }

            hash.AppendData(data: bytes);
        }

        var identity = Convert.ToHexString(inArray: hash.GetHashAndReset());

        lock (ProducerCaptureGate)
        {
            if (_producerCaptureCount >= MaximumProducerCaptures || !CapturedProducerIdentities.Add(item: identity))
            {
                return null;
            }

            Volatile.Write(
                location: ref _producerCaptureCount,
                value: CapturedProducerIdentities.Count);
        }

        return identity;
    }
}
