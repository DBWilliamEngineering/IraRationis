// /*
//  * @file VersionedUploadBuffer.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Resources\VersionedUploadBuffer.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using IraRationis.Graphics.Resources.Models;

namespace IraRationis.Graphics.Resources;

/// <summary>
///     Single-owner, explicitly written CPU buffer and its host upload state.
///     One snapshot may be outstanding; writes during that lifetime remain dirty.
///     This does not track raw pointer writes, aliases, or GPU-authored contents.
/// </summary>
internal sealed class VersionedUploadBuffer
{
    //TODO: Damon William William -> Integrate raw guest writes and physical aliases before using versions to skip general title uploads.
    private const int MaximumBytes = 16 * 1024 * 1024;

    private readonly byte[] _data;

    private readonly int _owner = Environment.CurrentManagedThreadId;

    private ulong _completedVersion;

    private int _dirtyEnd;

    private int _dirtyStart;

    private VersionedUploadBufferSnapshot? _pending;

    private bool _submitted;

    private ulong _version = 1;

    internal VersionedUploadBuffer(
        int length)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(
            value: length,
            other: 1);

        ArgumentOutOfRangeException.ThrowIfGreaterThan(
            value: length,
            other: MaximumBytes);

        _data = new byte[length];

        _dirtyEnd = length;
    }

    internal ulong CompletedVersion
    {
        get
        {
            CheckOwner();

            return _completedVersion;
        }
    }

    internal void Write(
        int offset,
        ReadOnlySpan<byte> source)
    {
        CheckOwner();

        if (offset < 0 || offset > _data.Length || source.Length > _data.Length - offset)
        {
            throw new ArgumentOutOfRangeException(
                paramName: nameof(offset),
                message: "Write exceeds owned buffer.");
        }

        var destination = _data.AsSpan(
            start: offset,
            length: source.Length);

        if (source.SequenceEqual(other: destination))
        {
            return;
        }

        var nextVersion = checked(_version + 1);

        source.CopyTo(destination: destination);

        _version = nextVersion;

        MergeDirty(
            start: offset,
            end: offset + source.Length);
    }

    internal VersionedUploadBufferSnapshot? Capture()
    {
        CheckOwner();

        if (_pending is not null)
        {
            throw new InvalidOperationException(message: "An upload snapshot is already outstanding.");
        }

        if (_dirtyStart == _dirtyEnd)
        {
            return null;
        }

        var bytes = _data
            .AsSpan(
                start: _dirtyStart,
                length: _dirtyEnd - _dirtyStart)
            .ToArray();

        var snapshot = new VersionedUploadBufferSnapshot(
            version: _version,
            offset: _dirtyStart,
            bytes: bytes);

        _pending = snapshot;

        _dirtyStart = 0;

        _dirtyEnd = 0;

        return snapshot;
    }

    internal void MarkSubmitted(
        VersionedUploadBufferSnapshot snapshot)
    {
        CheckPending(snapshot: snapshot);

        if (_submitted)
        {
            throw new InvalidOperationException(message: "Snapshot was already submitted.");
        }

        _submitted = true;
    }

    /// <summary>Only valid before native queue submission.</summary>
    internal void Cancel(
        VersionedUploadBufferSnapshot snapshot)
    {
        CheckPending(snapshot: snapshot);

        if (_submitted)
        {
            throw new InvalidOperationException(message: "Cannot cancel an in-flight upload.");
        }

        MergeDirty(
            start: snapshot.Offset,
            end: snapshot.Offset + snapshot.Bytes.Length);

        _pending = null;
    }

    /// <summary>The caller must have proved completion of this snapshot's GPU work.</summary>
    internal void CompleteAfterFenceWait(
        VersionedUploadBufferSnapshot snapshot)
    {
        CheckPending(snapshot: snapshot);

        if (!_submitted)
        {
            throw new InvalidOperationException(message: "Cannot complete an unsubmitted snapshot.");
        }

        _completedVersion = snapshot.Version;

        _pending = null;
        _submitted = false;
    }

    private void MergeDirty(
        int start,
        int end)
    {
        if (_dirtyStart == _dirtyEnd)
        {
            _dirtyStart = start;

            _dirtyEnd = end;

            return;
        }

        _dirtyStart = Math.Min(
            val1: _dirtyStart,
            val2: start);

        _dirtyEnd = Math.Max(
            val1: _dirtyEnd,
            val2: end);
    }

    private void CheckPending(
        VersionedUploadBufferSnapshot snapshot)
    {
        CheckOwner();

        ArgumentNullException.ThrowIfNull(argument: snapshot);

        if (!ReferenceEquals(
                objA: _pending,
                objB: snapshot))
        {
            throw new InvalidOperationException(message: "Snapshot does not belong to the active upload.");
        }
    }

    private void CheckOwner()
    {
        if (Environment.CurrentManagedThreadId != _owner)
        {
            throw new InvalidOperationException(message: "Upload state is owned by its creating thread.");
        }
    }
}
