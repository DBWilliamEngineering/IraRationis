// /*
//  * @file CachedPipelineCapture.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Diagnostics\CachedPipelineCapture.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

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
        Convert.FromHexString(s: "64A180D5D2BBFE03A3ECD8846DC980D5B999FE03E354A3FE");

    private static readonly byte[] EntityMaskFullscreenVertexIdentity =
        Convert.FromHexString(s: "6D7380D58855FE0374DFD298A7EE80D5AE43FF0354727EA5");

    private static readonly string? CachedPipelineCapturePath =
        Environment.GetEnvironmentVariable(variable: "IRX_PIPELINE_CACHE_CAPTURE_DIR");

    private static int _entityMaskClearCopyDepthCaptured;

    private static void CaptureCachedPipeline(
        nint address,
        bool graphics,
        long call,
        bool sampled)
    {
        var findEntityMask = graphics && Volatile.Read(location: ref _entityMaskClearCopyDepthCaptured) == 0;

        if (string.IsNullOrWhiteSpace(value: CachedPipelineCapturePath)
            || address == 0
            || (!sampled
                && !findEntityMask
                && (!graphics
                    || Volatile.Read(location: ref _producerCaptureCount) >= MaximumProducerCaptures
                    || Interlocked.Read(location: ref _producerCandidateCount) >= MaximumProducerCandidates)))
        {
            return;
        }

        var systemError = Marshal.GetLastSystemError();
        var interopError = Marshal.GetLastPInvokeError();
        var entityMaskMatch = false;

        try
        {
            var descriptorBytes = CachedPipelineDescriptorReader.DescriptorBytes(graphics: graphics);
            Span<byte> descriptor = stackalloc byte[descriptorBytes];

            if (!TryReadGuestMemory(
                    address: (ulong)address,
                    destination: descriptor))
            {
                if (sampled)
                {
                    Console.Error.WriteLine(
                        value: $"[graphics] Cached pipeline descriptor unreadable; graphics={graphics}; call={call}.");
                }

                return;
            }

            Span<CachedPipelineRange> ranges =
                stackalloc CachedPipelineRange[CachedPipelineDescriptorReader.MaximumRangeCount];

            var valid = CachedPipelineDescriptorReader.TryDecode(
                descriptor: descriptor,
                graphics: graphics,
                ranges: ranges,
                root: out var root);

            entityMaskMatch = findEntityMask
                && valid
                && MatchesCachedEntityMaskPipeline(ranges: ranges)
                && Interlocked.CompareExchange(
                    location1: ref _entityMaskClearCopyDepthCaptured,
                    value: 1,
                    comparand: 0)
                == 0;

            var producerIdentity = graphics && valid && !entityMaskMatch
                ? ReserveProducerCandidate(
                    ranges: ranges,
                    root: root)
                : null;

            if (!sampled && !entityMaskMatch && producerIdentity == null)
            {
                return;
            }

            var kind = graphics
                ? "graphics"
                : "compute";

            var directory = Path.Combine(
                path1: CachedPipelineCapturePath,
                path2: $"{kind}-{call.ToString(provider: CultureInfo.InvariantCulture)}");

            Directory.CreateDirectory(path: directory);

            File.WriteAllBytes(
                path: Path.Combine(
                    path1: directory,
                    path2: "descriptor.bin"),
                bytes: descriptor);

            using var report = File.CreateText(
                path: Path.Combine(
                    path1: directory,
                    path2: "pipeline.txt"));

            report.WriteLine(
                value: $"kind={kind}; call={call}; presents={Interlocked.Read(location: ref _presentSuccesses)}.");

            if (entityMaskMatch)
            {
                report.WriteLine(value: "target=EntityMaskClearColorCopyDepth.");
            }

            if (!valid)
            {
                report.WriteLine(value: "Descriptor payload ranges failed validation.");

                return;
            }

            if (producerIdentity != null)
            {
                report.WriteLine(
                    value:
                    $"producerCandidateSha256={producerIdentity}; candidates={Interlocked.Read(location: ref _producerCandidateCount)}.");
            }

            report.WriteLine(value: $"root=0x{root:X}.");
            var remaining = CachedPipelineSampleBudget;
            var rangeCount = CachedPipelineDescriptorReader.RangeCount(graphics: graphics);

            WriteCachedRootSignature(
                directory: directory,
                report: report,
                address: root,
                remaining: ref remaining);

            for (var index = 0; index < rangeCount; index++)
            {
                WriteCachedPipelineRange(
                    directory: directory,
                    report: report,
                    range: ranges[index: index],
                    label: CachedPipelineRangeLabel(index: index),
                    remaining: ref remaining);
            }

            if (entityMaskMatch)
            {
                report.Flush();

                Console.Error.WriteLine(
                    value: $"[graphics] Captured EntityMaskClearColorCopyDepth pipeline; call={call}.");
            }
        }
        catch (Exception exception) when (exception is IOException
                                              or UnauthorizedAccessException
                                              or ArgumentException
                                              or NotSupportedException
                                              or OutOfMemoryException)
        {
            if (entityMaskMatch)
            {
                Volatile.Write(
                    location: ref _entityMaskClearCopyDepthCaptured,
                    value: 0);
            }

            Console.Error.WriteLine(value: $"[graphics] Cached pipeline capture failed: {exception.Message}");
        }
        finally
        {
            Marshal.SetLastPInvokeError(error: interopError);
            Marshal.SetLastSystemError(error: systemError);
        }
    }

    private static bool MatchesCachedEntityMaskPipeline(
        ReadOnlySpan<CachedPipelineRange> ranges)
    {
        Span<byte> identity = stackalloc byte[CachedProgramIdentityBytes];
        var pixel = ranges[index: GraphicsPixelCodeRange];
        var vertex = ranges[index: GraphicsVertexCodeRange];

        return pixel.ByteCount >= identity.Length
            && vertex.ByteCount >= identity.Length
            && TryReadGuestMemory(
                address: pixel.Address,
                destination: identity)
            && identity.SequenceEqual(other: EntityMaskClearCopyDepthPixelIdentity)
            && TryReadGuestMemory(
                address: vertex.Address,
                destination: identity)
            && identity.SequenceEqual(other: EntityMaskFullscreenVertexIdentity);
    }

    private static void WriteCachedRootSignature(
        string directory,
        TextWriter report,
        ulong address,
        ref int remaining)
    {
        Span<byte> header = stackalloc byte[sizeof(RootSignatureObject)];

        if (!IsRootSignature(value: (nint)address)
            || !TryReadGuestMemory(
                address: address,
                destination: header))
        {
            return;
        }

        var root = MemoryMarshal.Read<RootSignatureObject>(source: header);

        if (root.BlobSize <= MaximumRootSignatureBytes)
        {
            var blob = new CachedPipelineRange(
                Address: address + (ulong)header.Length,
                ByteCount: (int)root.BlobSize);

            WriteCachedPipelineRange(
                directory: directory,
                report: report,
                range: blob,
                label: "root",
                remaining: ref remaining);
        }
    }

    private static void WriteCachedPipelineRange(
        string directory,
        TextWriter report,
        CachedPipelineRange range,
        string label,
        ref int remaining)
    {
        if (range.ByteCount == 0)
        {
            return;
        }

        var bytesToRead = range.ByteCount <= remaining
            ? range.ByteCount
            : Math.Min(
                val1: range.ByteCount,
                val2: Math.Min(
                    val1: remaining,
                    val2: CachedProgramIdentityBytes));

        if (bytesToRead == 0)
        {
            report.WriteLine(value: $"range={label}; bytes={range.ByteCount}; capture=overBudget.");

            return;
        }

        var payload = new byte[bytesToRead];
        remaining -= bytesToRead;

        if (!TryReadGuestMemory(
                address: range.Address,
                destination: payload))
        {
            report.WriteLine(value: $"range={label}; bytes={range.ByteCount}; capture=unreadable.");

            return;
        }

        var complete = bytesToRead == range.ByteCount;

        var prefix = Convert.ToHexString(
            bytes: payload.AsSpan(
                start: 0,
                length: Math.Min(
                    val1: payload.Length,
                    val2: CachedProgramIdentityBytes)));

        report.WriteLine(
            value: $"range={label}; address=0x{range.Address:X}; bytes={range.ByteCount}; captured={bytesToRead}; "
            + $"complete={complete}; prefix={prefix}; capturedSha256={Convert.ToHexString(inArray: SHA256.HashData(source: payload))}.");

        File.WriteAllBytes(
            path: Path.Combine(
                path1: directory,
                path2: label + ".bin"),
            bytes: payload);
    }

    private static string CachedPipelineRangeLabel(
        int index)
    {
        return index switch
        {
            CachedPipelineDescriptorReader.StateRangeIndex => "state",
            CachedPipelineDescriptorReader.OutputRangeIndex => "outputs",
            var _ => ((index - CachedPipelineDescriptorReader.ShaderRangeStart)
                    / CachedPipelineDescriptorReader.ShaderRangeStride).ToString(provider: CultureInfo.InvariantCulture)
                + (index % CachedPipelineDescriptorReader.ShaderRangeStride == 0
                    ? "-code"
                    : "-metadata")
        };
    }
}
