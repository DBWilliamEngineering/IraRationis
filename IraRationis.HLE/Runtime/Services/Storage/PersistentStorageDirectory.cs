// /*
//  * @file PersistentStorageDirectory.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.HLE\Runtime\Services\Storage\PersistentStorageDirectory.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.ComponentModel;
using System.Runtime.InteropServices;
using IraRationis.HLE.Runtime.Services.Storage.Models;

namespace IraRationis.HLE.Runtime.Services.Storage;

internal sealed class PersistentStorageDirectory
{
    private const int DefaultMaximumEntries = 4096;

    private readonly ulong _capacityBytes;

    private readonly int _maximumEntries;

    internal PersistentStorageDirectory(
        string directory,
        ulong capacityBytes = 0,
        int maximumEntries = DefaultMaximumEntries)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(argument: directory);

        ArgumentOutOfRangeException.ThrowIfLessThan(
            value: maximumEntries,
            other: 1);

        Path = System.IO.Path.GetFullPath(path: directory);
        _capacityBytes = capacityBytes;
        _maximumEntries = maximumEntries;

        EnsureExists();
    }

    internal string Path
    {
        get;
    }

    internal void EnsureExists()
    {
        Directory.CreateDirectory(path: Path);
    }

    internal PersistentStorageSpaceInfo ReadSpaceInfo()
    {
        EnsureExists();

        var usedBytes = MeasureUsedBytes();

        if (PersistentStorageNativeMethods.GetDiskFreeSpace(
                directory: Path,
                availableBytes: out var availableBytes,
                totalBytes: out var totalBytes,
                totalFreeBytes: out var totalFreeBytes)
            == 0)
        {
            throw new Win32Exception(error: Marshal.GetLastPInvokeError());
        }

        var capacity = _capacityBytes == 0
            ? totalBytes
            : Math.Min(
                val1: _capacityBytes,
                val2: totalBytes);

        var remainingCapacity = capacity > usedBytes
            ? capacity - usedBytes
            : 0;

        var remainingBytes = Math.Min(
            val1: remainingCapacity,
            val2: totalFreeBytes);

        return new PersistentStorageSpaceInfo
        {
            AvailableFreeBytes = Math.Min(
                val1: availableBytes,
                val2: remainingBytes),
            TotalFreeBytes = remainingBytes,
            UsedBytes = usedBytes,
            TotalBytes = capacity
        };
    }

    private ulong MeasureUsedBytes()
    {
        // O(entries), capped at 4096 by default; only this title's directory is traversed.
        //TODO: Damon William William -> Replace bounded scans with accounting once guest file writes share one ownership boundary.
        var pending = new Stack<string>();
        pending.Push(item: Path);
        var visitedEntries = 0;
        var usedBytes = 0UL;

        while (pending.TryPop(result: out var directory))
        {
            foreach (var entry in Directory.EnumerateFileSystemEntries(path: directory))
            {
                if (++visitedEntries > _maximumEntries)
                {
                    throw new IOException(message: "Persistent storage usage exceeded the bounded directory scan.");
                }

                var attributes = File.GetAttributes(path: entry);

                if ((attributes & FileAttributes.ReparsePoint) != 0)
                {
                    continue;
                }

                if ((attributes & FileAttributes.Directory) != 0)
                {
                    pending.Push(item: entry);
                }
                else
                {
                    usedBytes = checked(usedBytes + (ulong)new FileInfo(fileName: entry).Length);
                }
            }
        }

        return usedBytes;
    }
}
