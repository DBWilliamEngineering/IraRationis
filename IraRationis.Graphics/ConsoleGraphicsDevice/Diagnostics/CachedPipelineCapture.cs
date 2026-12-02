/*
 * @file CachedPipelineCapture.cs
 * @description Captures sampled guest pipeline-cache descriptors and their bounded payloads.
 * @author Damon William
 * @date 2026-11-28
 */

using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using IraRationis.Graphics.RootSignatures.Models;
using IraRationis.Graphics.Shaders;
using IraRationis.Graphics.Shaders.Models;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private const int CachedPipelineSampleBudget = 2 * 1024 * 1024;
    private const int CachedProgramIdentityBytes = 24;
    private const int GraphicsPixelCodeRange = CachedPipelineDescriptorReader.ShaderRangeStart;
    private const int GraphicsVertexCodeRange =
        GraphicsPixelCodeRange + CachedPipelineDescriptorReader.ShaderRangeStride;

    private static readonly byte[] EntityMaskClearCopyDepthPixelIdentity =
        Convert.FromHexString("64A180D5D2BBFE03A3ECD8846DC980D5B999FE03E354A3FE");

    private static readonly byte[] EntityMaskFullscreenVertexIdentity =
        Convert.FromHexString("6D7380D58855FE0374DFD298A7EE80D5AE43FF0354727EA5");

    private static readonly string? CachedPipelineCapturePath =
        Environment.GetEnvironmentVariable("IRX_PIPELINE_CACHE_CAPTURE_DIR");
    private static int _entityMaskClearCopyDepthCaptured;

    private static void CaptureCachedPipeline(nint address, bool graphics, long call, bool sampled)
    {
        var findEntityMask = graphics && Volatile.Read(ref _entityMaskClearCopyDepthCaptured) == 0;

        if (string.IsNullOrWhiteSpace(CachedPipelineCapturePath) || address == 0 ||
            (!sampled && !findEntityMask
                      && (!graphics || Volatile.Read(ref _producerCaptureCount) >= MaximumProducerCaptures ||
                          Interlocked.Read(ref _producerCandidateCount) >= MaximumProducerCandidates)))
        {
            return;
        }

        var systemError = Marshal.GetLastSystemError();
        var interopError = Marshal.GetLastPInvokeError();
        var entityMaskMatch = false;

        try
        {
            var descriptorBytes = CachedPipelineDescriptorReader.DescriptorBytes(graphics);
            Span<byte> descriptor = stackalloc byte[descriptorBytes];

            if (!TryReadGuestMemory((ulong)address, descriptor))
            {
                if (sampled)
                {
                    Console.Error.WriteLine(
                        $"[graphics] Cached pipeline descriptor unreadable; graphics={graphics}; call={call}.");
                }

                return;
            }

            Span<CachedPipelineRange> ranges =
                stackalloc CachedPipelineRange[CachedPipelineDescriptorReader.MaximumRangeCount];
            var valid = CachedPipelineDescriptorReader.TryDecode(descriptor, graphics, ranges, out var root);
            entityMaskMatch = findEntityMask && valid && MatchesCachedEntityMaskPipeline(ranges) &&
                              Interlocked.CompareExchange(ref _entityMaskClearCopyDepthCaptured, 1, 0) == 0;

            var producerIdentity = graphics && valid && !entityMaskMatch
                ? ReserveProducerCandidate(ranges, root)
                : null;

            if (!sampled && !entityMaskMatch && producerIdentity == null)
            {
                return;
            }

            var kind = graphics ? "graphics" : "compute";
            var directory = Path.Combine(CachedPipelineCapturePath,
                $"{kind}-{call.ToString(CultureInfo.InvariantCulture)}");
            Directory.CreateDirectory(directory);
            File.WriteAllBytes(Path.Combine(directory, "descriptor.bin"), descriptor);

            using var report = File.CreateText(Path.Combine(directory, "pipeline.txt"));
            report.WriteLine($"kind={kind}; call={call}; presents={Interlocked.Read(ref _presentSuccesses)}.");

            if (entityMaskMatch)
            {
                report.WriteLine("target=EntityMaskClearColorCopyDepth.");
            }

            if (!valid)
            {
                report.WriteLine("Descriptor payload ranges failed validation.");

                return;
            }

            if (producerIdentity != null)
            {
                report.WriteLine(
                    $"producerCandidateSha256={producerIdentity}; candidates={Interlocked.Read(ref _producerCandidateCount)}.");
            }

            report.WriteLine($"root=0x{root:X}.");
            var remaining = CachedPipelineSampleBudget;
            var rangeCount = CachedPipelineDescriptorReader.RangeCount(graphics);

            WriteCachedRootSignature(directory, report, root, ref remaining);

            for (var index = 0; index < rangeCount; index++)
            {
                WriteCachedPipelineRange(directory, report, ranges[index], CachedPipelineRangeLabel(index),
                    ref remaining);
            }

            if (entityMaskMatch)
            {
                report.Flush();
                Console.Error.WriteLine($"[graphics] Captured EntityMaskClearColorCopyDepth pipeline; call={call}.");
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException
                                              or NotSupportedException or OutOfMemoryException)
        {
            if (entityMaskMatch)
            {
                Volatile.Write(ref _entityMaskClearCopyDepthCaptured, 0);
            }

            Console.Error.WriteLine($"[graphics] Cached pipeline capture failed: {exception.Message}");
        }
        finally
        {
            Marshal.SetLastPInvokeError(interopError);
            Marshal.SetLastSystemError(systemError);
        }
    }

    private static bool MatchesCachedEntityMaskPipeline(ReadOnlySpan<CachedPipelineRange> ranges)
    {
        Span<byte> identity = stackalloc byte[CachedProgramIdentityBytes];
        var pixel = ranges[GraphicsPixelCodeRange];
        var vertex = ranges[GraphicsVertexCodeRange];

        return pixel.ByteCount >= identity.Length && vertex.ByteCount >= identity.Length &&
               TryReadGuestMemory(pixel.Address, identity)
               && identity.SequenceEqual(EntityMaskClearCopyDepthPixelIdentity) &&
               TryReadGuestMemory(vertex.Address, identity)
               && identity.SequenceEqual(EntityMaskFullscreenVertexIdentity);
    }

    private static void WriteCachedRootSignature(string directory, TextWriter report, ulong address, ref int remaining)
    {
        Span<byte> header = stackalloc byte[sizeof(RootSignatureObject)];

        if (!IsRootSignature((nint)address) || !TryReadGuestMemory(address, header))
        {
            return;
        }

        var root = MemoryMarshal.Read<RootSignatureObject>(header);

        if (root.BlobSize <= MaximumRootSignatureBytes)
        {
            var blob = new CachedPipelineRange(address + (ulong)header.Length, (int)root.BlobSize);
            WriteCachedPipelineRange(directory, report, blob, "root", ref remaining);
        }
    }

    private static void WriteCachedPipelineRange(string directory, TextWriter report, CachedPipelineRange range,
        string label, ref int remaining)
    {
        if (range.ByteCount == 0)
        {
            return;
        }

        var bytesToRead = range.ByteCount <= remaining
            ? range.ByteCount
            : Math.Min(range.ByteCount,
                Math.Min(remaining, CachedProgramIdentityBytes));

        if (bytesToRead == 0)
        {
            report.WriteLine($"range={label}; bytes={range.ByteCount}; capture=overBudget.");

            return;
        }

        var payload = new byte[bytesToRead];
        remaining -= bytesToRead;

        if (!TryReadGuestMemory(range.Address, payload))
        {
            report.WriteLine($"range={label}; bytes={range.ByteCount}; capture=unreadable.");

            return;
        }

        var complete = bytesToRead == range.ByteCount;
        var prefix = Convert.ToHexString(payload.AsSpan(0, Math.Min(payload.Length, CachedProgramIdentityBytes)));

        report.WriteLine(
            $"range={label}; address=0x{range.Address:X}; bytes={range.ByteCount}; captured={bytesToRead}; " +
            $"complete={complete}; prefix={prefix}; capturedSha256={Convert.ToHexString(SHA256.HashData(payload))}.");
        File.WriteAllBytes(Path.Combine(directory, label + ".bin"), payload);
    }

    private static string CachedPipelineRangeLabel(int index)
    {
        return index switch
        {
            CachedPipelineDescriptorReader.StateRangeIndex => "state",
            CachedPipelineDescriptorReader.OutputRangeIndex => "outputs",
            _ => ((index - CachedPipelineDescriptorReader.ShaderRangeStart) /
                  CachedPipelineDescriptorReader.ShaderRangeStride).ToString(CultureInfo.InvariantCulture) +
                 (index % CachedPipelineDescriptorReader.ShaderRangeStride == 0 ? "-code" : "-metadata")
        };
    }
}
