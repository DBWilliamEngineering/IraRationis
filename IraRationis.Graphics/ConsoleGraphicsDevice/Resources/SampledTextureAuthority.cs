// /*
//  * @file SampledTextureAuthority.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Resources\SampledTextureAuthority.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

/*
 * @file SampledTextureAuthority.cs
 * @description Resolves CPU texture snapshots against ordered GPU reservations.
 * @author Damon William
 * @date 2026-12-04
 * @details The mapping provider holds its view lock through CPU reads. GPU work starts after both locks are released.
 */

using System.Collections.Immutable;
using IraRationis.Graphics.Diagnostics.Models;
using IraRationis.Graphics.Resources.Models;
using TerraFX.Interop.DirectX;
using Run = (ulong SectionId, ulong ByteOffset, ulong ByteLength);

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static partial class ConsoleGraphicsDevice
{
    private const uint TextureAttachmentFlags = (uint)(D3D12_RESOURCE_FLAGS.D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET
        | D3D12_RESOURCE_FLAGS.D3D12_RESOURCE_FLAG_ALLOW_DEPTH_STENCIL);
    private const uint TextureGpuWriteFlags
        = TextureAttachmentFlags | (uint)D3D12_RESOURCE_FLAGS.D3D12_RESOURCE_FLAG_ALLOW_UNORDERED_ACCESS;

    private static Func<long, ulong, ulong, bool>? _reserveTextureGpuBacking;

    private static Action<long>? _retireTextureGpuBacking;

    private static MappedTextureSnapshot? _captureMappedTextureBacking;

    private static bool _textureReservationHistoryIncomplete;

    public static void ConfigureSampledTextureAuthority(
        Func<long, ulong, ulong, bool> reserve,
        Action<long> retire,
        MappedTextureSnapshot capture)
    {
        ArgumentNullException.ThrowIfNull(argument: reserve);
        ArgumentNullException.ThrowIfNull(argument: retire);
        ArgumentNullException.ThrowIfNull(argument: capture);

        lock (GpuWritableBackingGate)
        {
            if (_reserveTextureGpuBacking is not null)
            {
                throw new InvalidOperationException(message: "Sampled texture authority is already configured.");
            }

            _reserveTextureGpuBacking = reserve;
            _retireTextureGpuBacking = retire;
            _captureMappedTextureBacking = capture;
        }
    }

    private static void TrackTextureGpuReservation(
        long generation,
        ulong address,
        ulong bytes)
    {
        if (!_textureReservationHistoryIncomplete
            && (_reserveTextureGpuBacking is not { } reserve
                || !reserve(
                    arg1: generation,
                    arg2: address,
                    arg3: bytes)))
        {
            _textureReservationHistoryIncomplete = true;
        }
    }

    private static void RetireTextureGpuReservation(
        long generation)
    {
        lock (GpuWritableBackingGate)
        {
            _retireTextureGpuBacking?.Invoke(obj: generation);
        }
    }

    private static MappedTextureSnapshotStatus CaptureCpuTextureBytes(
        ulong address,
        ulong bytes,
        ImmutableArray<Run> expected,
        Func<bool> read,
        out string failure,
        ReadOnlySpan<(ulong Address, ulong Bytes)> activeRanges = default,
        bool allowRetiredPrivate = false)
    {
        using var timing = BeginTiming(stage: GraphicsStage.TextureSnapshot);

        CpuTextureAuthority authority;
        (ulong Start, ulong End) overlap;
        MappedTextureSnapshotStatus status;

        lock (GpuWritableBackingGate)
        {
            authority = AssessCpuTextureRange(
                history: GpuWritableBackings,
                incomplete: _gpuWritableBackingHistoryIncomplete,
                address: address,
                bytes: bytes,
                overlap: out overlap);

            if (_captureMappedTextureBacking is { } capture
                && authority is CpuTextureAuthority.Available or CpuTextureAuthority.HistoricalOverlap)
            {
                status = _textureReservationHistoryIncomplete
                    ? MappedTextureSnapshotStatus.HistoryIncomplete
                    : capture(
                        address: address,
                        bytes: bytes,
                        expected: expected,
                        allowUntracked: authority == CpuTextureAuthority.Available,
                        read: read,
                        activeRanges: activeRanges,
                        allowRetiredPrivate: allowRetiredPrivate);
            }
            else if (authority == CpuTextureAuthority.Available && expected.IsDefaultOrEmpty)
            {
                status = read()
                    ? MappedTextureSnapshotStatus.Captured
                    : MappedTextureSnapshotStatus.ReadFailed;
            }
            else
            {
                status = MappedTextureSnapshotStatus.Untracked;
            }
        }

        if (status is MappedTextureSnapshotStatus.Captured or MappedTextureSnapshotStatus.CapturedRetiredPrivate)
        {
            if (authority == CpuTextureAuthority.HistoricalOverlap)
            {
                var backing = status == MappedTextureSnapshotStatus.CapturedRetiredPrivate
                    ? "private-committed"
                    : "tracked-mapped";

                TraceGraphicsSuccess(
                    message: $"[graphics] DGTE TEXTURE SNAPSHOT: retired virtual overlap; "
                    + $"backing={backing}; address=0x{address:X}; bytes={bytes}; "
                    + $"historicalRange=[0x{overlap.Start:X},0x{overlap.End:X}).");
            }

            failure = string.Empty;

            return MappedTextureSnapshotStatus.Captured;
        }

        failure = $"CPU authority={authority}; mappedSnapshot={status}; address=0x{address:X}; bytes={bytes}; "
            + $"historicalRange=[0x{overlap.Start:X},0x{overlap.End:X})";

        return status;
    }
}
