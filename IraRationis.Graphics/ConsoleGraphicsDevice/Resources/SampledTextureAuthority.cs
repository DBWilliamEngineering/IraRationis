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

public static unsafe partial class ConsoleGraphicsDevice
{
    private const uint TextureAttachmentFlags = (uint)(D3D12_RESOURCE_FLAGS.D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET |
                                                       D3D12_RESOURCE_FLAGS.D3D12_RESOURCE_FLAG_ALLOW_DEPTH_STENCIL);
    private const uint TextureGpuWriteFlags = TextureAttachmentFlags |
                                               (uint)D3D12_RESOURCE_FLAGS.D3D12_RESOURCE_FLAG_ALLOW_UNORDERED_ACCESS;

    private static Func<long, ulong, ulong, bool>? _reserveTextureGpuBacking;
    private static Action<long>? _retireTextureGpuBacking;
    private static MappedTextureSnapshot? _captureMappedTextureBacking;
    private static bool _textureReservationHistoryIncomplete;

    public static void ConfigureSampledTextureAuthority(Func<long, ulong, ulong, bool> reserve, Action<long> retire,
        MappedTextureSnapshot capture)
    {
        ArgumentNullException.ThrowIfNull(reserve);
        ArgumentNullException.ThrowIfNull(retire);
        ArgumentNullException.ThrowIfNull(capture);

        lock (GpuWritableBackingGate)
        {
            if (_reserveTextureGpuBacking is not null)
            {
                throw new InvalidOperationException("Sampled texture authority is already configured.");
            }

            _reserveTextureGpuBacking = reserve;
            _retireTextureGpuBacking = retire;
            _captureMappedTextureBacking = capture;
        }
    }

    private static void TrackTextureGpuReservation(long generation, ulong address, ulong bytes)
    {
        if (!_textureReservationHistoryIncomplete &&
            (_reserveTextureGpuBacking is not { } reserve || !reserve(generation, address, bytes)))
        {
            _textureReservationHistoryIncomplete = true;
        }
    }

    private static void RetireTextureGpuReservation(long generation)
    {
        lock (GpuWritableBackingGate)
        {
            _retireTextureGpuBacking?.Invoke(generation);
        }
    }

    private static MappedTextureSnapshotStatus CaptureCpuTextureBytes(ulong address, ulong bytes,
        ImmutableArray<Run> expected, Func<bool> read, out string failure,
        ReadOnlySpan<(ulong Address, ulong Bytes)> activeRanges = default, bool allowRetiredPrivate = false)
    {
        using var timing = BeginTiming(GraphicsStage.TextureSnapshot);

        CpuTextureAuthority authority;
        (ulong Start, ulong End) overlap;
        MappedTextureSnapshotStatus status;

        lock (GpuWritableBackingGate)
        {
            authority = AssessCpuTextureRange(GpuWritableBackings, _gpuWritableBackingHistoryIncomplete,
                address, bytes, out overlap);

            if (_captureMappedTextureBacking is { } capture &&
                authority is CpuTextureAuthority.Available or CpuTextureAuthority.HistoricalOverlap)
            {
                status = _textureReservationHistoryIncomplete
                    ? MappedTextureSnapshotStatus.HistoryIncomplete
                    : capture(address, bytes, expected, authority == CpuTextureAuthority.Available, read, activeRanges,
                        allowRetiredPrivate);
            }
            else if (authority == CpuTextureAuthority.Available && expected.IsDefaultOrEmpty)
            {
                status = read() ? MappedTextureSnapshotStatus.Captured : MappedTextureSnapshotStatus.ReadFailed;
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

                TraceGraphicsSuccess($"[graphics] DGTE TEXTURE SNAPSHOT: retired virtual overlap; " +
                                     $"backing={backing}; address=0x{address:X}; bytes={bytes}; " +
                                     $"historicalRange=[0x{overlap.Start:X},0x{overlap.End:X}).");
            }

            failure = string.Empty;

            return MappedTextureSnapshotStatus.Captured;
        }

        failure = $"CPU authority={authority}; mappedSnapshot={status}; address=0x{address:X}; bytes={bytes}; " +
                  $"historicalRange=[0x{overlap.Start:X},0x{overlap.End:X})";

        return status;
    }
}
