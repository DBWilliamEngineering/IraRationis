// SPDX-License-Identifier: GPL-3.0-or-later
// Bounded, content-addressed candidate capture. Never publishes a guest pipeline.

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
    private static readonly HashSet<string> CapturedProducerIdentities = new(StringComparer.Ordinal);
    private static int _producerCaptureCount;
    private static long _producerCandidateCount;

    private static string? ReserveProducerCandidate(ReadOnlySpan<CachedPipelineRange> ranges, ulong root)
    {
        if (Volatile.Read(ref _producerCaptureCount) >= MaximumProducerCaptures ||
            Interlocked.Read(ref _producerCandidateCount) >= MaximumProducerCandidates || !IsRootSignature((nint)root))
        {
            return null;
        }

        var output = ranges[CachedPipelineDescriptorReader.OutputRangeIndex];

        if (output.ByteCount is < 80 or > 16384)
        {
            return null;
        }

        Span<byte> outputBytes = stackalloc byte[output.ByteCount];

        if (!TryReadGuestMemory(output.Address, outputBytes)
            || !CachedGraphicsOutputReader.TryRead(outputBytes, out var layout) ||
            layout.DepthFormat != 20 || layout.SampleCount != 1)
        {
            return null;
        }

        var targets = layout.RenderTargetFormats.Span;

        // Depth-only, or potentially relevant color/depth passes. Actual producer identity
        // still depends on the stage code and state, not just the target formats.
        if (!targets.IsEmpty && !targets.Contains((byte)28))
        {
            return null;
        }

        if (Interlocked.Increment(ref _producerCandidateCount) > MaximumProducerCandidates)
        {
            return null;
        }

        var rootBytes = RootSignatureBlob((nint)root);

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
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Span<byte> length = stackalloc byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(length, rootBytes.Length);
        hash.AppendData(length);
        hash.AppendData(rootBytes);

        foreach (var range in ranges)
        {
            BinaryPrimitives.WriteInt32LittleEndian(length, range.ByteCount);
            hash.AppendData(length);

            if (range.ByteCount == 0)
            {
                continue;
            }

            var bytes = new byte[range.ByteCount];

            if (!TryReadGuestMemory(range.Address, bytes))
            {
                return null;
            }

            hash.AppendData(bytes);
        }

        var identity = Convert.ToHexString(hash.GetHashAndReset());

        lock (ProducerCaptureGate)
        {
            if (_producerCaptureCount >= MaximumProducerCaptures || !CapturedProducerIdentities.Add(identity))
            {
                return null;
            }

            Volatile.Write(ref _producerCaptureCount, CapturedProducerIdentities.Count);
        }

        return identity;
    }
}
