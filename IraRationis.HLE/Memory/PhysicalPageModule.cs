// /*
//  * @file PhysicalPageModule.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.HLE\Memory\PhysicalPageModule.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using IraRationis.HLE.Memory.Models;
using IraRationis.HLE.Runtime.Models;
using Microsoft.Win32.SafeHandles;

namespace IraRationis.HLE.Memory;

public static unsafe partial class PhysicalPageModule
{
    private const ulong PageSize = 65536;

    private const ulong FramesPerPage = 16;

    private const ulong LastPage = 1UL << 25;

    private const uint PageReadWrite = 4;

    private const uint SectionReserve = 0x04000000;

    private const uint MemCommit = 0x1000;

    private const uint MemRelease = 0x8000;

    private const uint MemPreservePlaceholder = 2;

    private const uint MemReplacePlaceholder = 0x4000;

    private static readonly object Gate = new();

    // Lock order: Gate (page identifiers/storage) -> ViewGate (virtual mapping index).
    // Snapshot readers never acquire Gate; storage writes do not mutate Views.
    private static readonly object ViewGate = new();

    private static readonly Dictionary<ulong, PhysicalPageSlice> Pages = [];

    private static readonly MappedViewIndex<PhysicalPageView> Views = new();

    private static ulong _nextPage = 0x100000;

    public static HleModule Create()
    {
        return new HleModule(
            Name: "physical-pages",
            Dlls: ["xmem.dll"],
            Exports:
            [
                new HleExport(
                    Name: "XMemAllocatePhysicalPages",
                    Address: (nuint)(delegate* unmanaged[Stdcall]<ulong, nuint*, nuint*, int>)&Allocate),
                new HleExport(
                    Name: "XMemFreePhysicalPages",
                    Address: (nuint)(delegate* unmanaged[Stdcall]<nuint, nuint*, int>)&Free),
                new HleExport(
                    Name: "XMemMapPhysicalPages",
                    Address: (nuint)(delegate* unmanaged[Stdcall]<nint, nuint, nuint*, nint>)&Map),
                new HleExport(
                    Name: "XMemMapPhysicalPagesScatter",
                    Address: (nuint)(delegate* unmanaged[Stdcall]<nint*, nuint, nuint*, int>)&Scatter)
            ]);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int Allocate(
        ulong flags,
        nuint* count,
        nuint* pages)
    {
        if (count == null || pages == null)
        {
            return 0;
        }

        var requested = (ulong)*count;

        *count = 0;

        try
        {
            lock (Gate)
            {
                if (requested == 0 || requested > (LastPage - _nextPage) / FramesPerPage)
                {
                    return 0;
                }

                var size = requested * PageSize;

                var handle = CreateFileMappingW(
                    file: -1,
                    attributes: 0,
                    protection: PageReadWrite | SectionReserve,
                    sizeHigh: (uint)(size >> 32),
                    sizeLow: (uint)size,
                    name: null);

                if (handle == 0)
                {
                    Report(
                        function: "CreateFileMappingW",
                        address: 0,
                        size: size);

                    return 0;
                }

                var section = new SafeFileHandle(
                    preexistingHandle: handle,
                    ownsHandle: true);

                var first = _nextPage;

                ulong inserted = 0;

                try
                {
                    for (ulong index = 0; index < requested; index++)
                    {
                        var page = first + index * FramesPerPage;

                        Pages.Add(
                            key: page,
                            value: new PhysicalPageSlice(
                                Section: section,
                                Index: index));

                        inserted++;

                        pages[index] = (nuint)page;
                    }
                }
                catch
                {
                    for (ulong index = 0; index < inserted; index++)
                    {
                        Pages.Remove(key: first + index * FramesPerPage);
                    }

                    section.Dispose();

                    throw;
                }

                _nextPage += requested * FramesPerPage;

                *count = (nuint)requested;

                Console.WriteLine(
                    value:
                    $"[xmem] Allocated {requested} physical pages ({size >> 20} MiB reserved, flags 0x{flags:X}).");

                return 1;
            }
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine(value: $"[xmem] Physical allocation failed: {exception.Message}");

            return 0;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int Free(
        nuint count,
        nuint* pages)
    {
        if (pages == null)
        {
            return 0;
        }

        lock (Gate)
        {
            for (nuint index = 0; index < count; index++)
            {
                // Existing views retain their section reference.
                Pages.Remove(key: pages[index]);
            }
        }

        return 1;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static nint Map(
        nint address,
        nuint count,
        nuint* pages)
    {
        try
        {
            lock (Gate)
            {
                return MapCore(
                    address: address,
                    count: count,
                    pages: pages);
            }
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine(value: $"[xmem] Map failed: {exception.Message}");

            return 0;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int Scatter(
        nint* addresses,
        nuint count,
        nuint* pages)
    {
        if (addresses == null)
        {
            return 0;
        }

        try
        {
            lock (Gate)
            {
                for (nuint index = 0; index < count; index++)
                {
                    var page = pages == null || pages[index] == 0
                        ? null
                        : pages + index;

                    if (MapCore(
                            address: addresses[index],
                            count: 1,
                            pages: page)
                        == 0)
                    {
                        return 0;
                    }
                }
            }

            return 1;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine(value: $"[xmem] Scatter failed: {exception.Message}");

            return 0;
        }
    }

    private static nint MapCore(
        nint address,
        ulong count,
        nuint* pages)
    {
        var start = (ulong)(nuint)address;

        if (address == 0
            || (start & (PageSize - 1)) != 0
            || count > (ulong.MaxValue - start) / PageSize
            || count > LastPage / FramesPerPage)
        {
            return 0;
        }

        if (count == 0)
        {
            return address;
        }

        // Resolve all physical IDs before changing the virtual mappings.
        var runs = new List<PhysicalPageRun>();

        if (pages != null)
        {
            for (ulong index = 0; index < count; index++)
            {
                if (!Pages.TryGetValue(
                        key: pages[index],
                        value: out var slice))
                {
                    return 0;
                }

                AppendRun(
                    runs: runs,
                    slice: slice);
            }
        }

        // Hold the view gate for the complete replacement, not page resolution or storage I/O.
        // Scatter calls MapCore once per replacement and releases ViewGate between them.
        lock (ViewGate)
        {
            if (!UnmapRange(
                    start: start,
                    size: count * PageSize))
            {
                return 0;
            }

            var current = start;

            foreach (var run in runs)
            {
                var length = run.Count * PageSize;

                if (!MapView(
                        address: current,
                        size: length,
                        slice: run.First))
                {
                    return 0;
                }

                current += length;
            }

            return address;
        }
    }

    private static void AppendRun(
        List<PhysicalPageRun> runs,
        PhysicalPageSlice slice,
        ulong count = 1)
    {
        if (runs.Count > 0)
        {
            var previous = runs[^1];

            if (ReferenceEquals(
                    objA: previous.First.Section,
                    objB: slice.Section)
                && previous.First.Index + previous.Count == slice.Index)
            {
                runs[^1] = previous with
                {
                    Count = previous.Count + count
                };

                return;
            }
        }

        runs.Add(
            item: new PhysicalPageRun(
                First: slice,
                Count: count));
    }

    private static bool UnmapRange(
        ulong start,
        ulong size)
    {
        // All view mutations and their OS mapping calls are serialized by ViewGate.
        Debug.Assert(condition: Monitor.IsEntered(obj: ViewGate));

        if (size == 0)
        {
            return true;
        }

        var end = start + size;

        var overlaps = Views.SnapshotOverlaps(
            address: start,
            size: size);

        foreach ((var address, var view) in overlaps)
        {
            if (UnmapViewOfFile2(
                    process: GetCurrentProcess(),
                    address: (nint)address,
                    flags: MemPreservePlaceholder)
                == 0)
            {
                Report(
                    function: "UnmapViewOfFile2",
                    address: address,
                    size: view.Size);

                return false;
            }

            Views.Remove(address: address);

            var viewEnd = address + view.Size;

            if (address < start
                && !MapView(
                    address: address,
                    size: start - address,
                    slice: view.Slice))
            {
                return false;
            }

            if (viewEnd > end
                && !MapView(
                    address: end,
                    size: viewEnd - end,
                    slice: view.Slice with
                    {
                        Index = view.Slice.Index + (end - address) / PageSize
                    }))
            {
                return false;
            }
        }

        return true;
    }

    private static bool MapView(
        ulong address,
        ulong size,
        PhysicalPageSlice slice)
    {
        Debug.Assert(condition: Monitor.IsEntered(obj: ViewGate));

        // Split a larger placeholder to fit this run. A complete placeholder
        // may reject the split; MapViewOfFile3 is the authoritative check.
        _ = VirtualFree(
            address: (nint)address,
            size: (nuint)size,
            freeType: MemRelease | MemPreservePlaceholder);

        var process = GetCurrentProcess();

        var mapped = MapViewOfFile3(
            mapping: slice.Section.DangerousGetHandle(),
            process: process,
            address: (nint)address,
            offset: slice.Index * PageSize,
            size: (nuint)size,
            allocation: MemReplacePlaceholder,
            protection: PageReadWrite,
            parameters: 0,
            count: 0);

        GC.KeepAlive(obj: slice.Section);

        if (mapped != (nint)address)
        {
            var error = Marshal.GetLastPInvokeError();

            if (mapped != 0)
            {
                _ = UnmapViewOfFile2(
                    process: process,
                    address: mapped,
                    flags: MemPreservePlaceholder);
            }

            // Adjacent placeholders may have been split by earlier scatter
            // operations. Try individual pages rather than assume contiguity.
            if (size > PageSize)
            {
                for (ulong offset = 0; offset < size; offset += PageSize)
                {
                    if (!MapView(
                            address: address + offset,
                            size: PageSize,
                            slice: slice with
                            {
                                Index = slice.Index + offset / PageSize
                            }))
                    {
                        return false;
                    }
                }

                return true;
            }

            Console.Error.WriteLine(
                value: $"[xmem] MapViewOfFile3 failed at 0x{address:X}, size 0x{size:X}, Win32 {error}.");

            return false;
        }

        if (VirtualAlloc(
                address: mapped,
                size: (nuint)size,
                allocation: MemCommit,
                protection: PageReadWrite)
            == 0)
        {
            Report(
                function: "VirtualAlloc (physical commit)",
                address: address,
                size: size);

            _ = UnmapViewOfFile2(
                process: process,
                address: mapped,
                flags: MemPreservePlaceholder);

            return false;
        }

        Views.Add(
            address: address,
            size: size,
            value: new PhysicalPageView(
                Size: size,
                Slice: slice));

        // Preserve exclusions when a GPU-reserved virtual range acquires new physical backing.
        // An incomplete history disables mapped CPU publication, not guest mapping itself.
        _ = ObserveGpuMapping(
            address: address,
            bytes: size,
            slice: slice);

        ObserveTextureGpuMapping(
            address: address,
            bytes: size,
            slice: slice);

        return true;
    }

    public static bool MapAlias(
        ulong destination,
        ulong source,
        ulong size)
    {
        // Source lookup is O(r log n) for r contiguous view portions among n views, independent of pages per portion.
        if (destination == 0
            || ((destination | source | size) & (PageSize - 1)) != 0
            || size > ulong.MaxValue - destination
            || size > ulong.MaxValue - source)
        {
            return false;
        }

        lock (Gate)
        {
            return MapAliasViews(
                destination: destination,
                source: source,
                size: size);
        }
    }

    private static bool MapAliasViews(
        ulong destination,
        ulong source,
        ulong size)
    {
        lock (ViewGate)
        {
            var runs = new List<PhysicalPageRun>();

            if (source != 0)
            {
                // Capture the source before unmapping; source and destination
                // may overlap and must still refer to the original pages.
                for (ulong offset = 0; offset < size;)
                {
                    var address = source + offset;

                    if (!Views.TryGetContaining(
                            address: address,
                            view: out var sourceView))
                    {
                        return false;
                    }

                    var view = sourceView.Value;
                    var viewOffset = address - sourceView.Key;

                    var length = Math.Min(
                        val1: view.Size - viewOffset,
                        val2: size - offset);

                    var slice = view.Slice with
                    {
                        Index = view.Slice.Index + viewOffset / PageSize
                    };

                    AppendRun(
                        runs: runs,
                        slice: slice,
                        count: length / PageSize);

                    offset += length;
                }
            }

            if (!UnmapRange(
                    start: destination,
                    size: size))
            {
                return false;
            }

            var current = destination;

            foreach (var run in runs)
            {
                var length = run.Count * PageSize;

                if (!MapView(
                        address: current,
                        size: length,
                        slice: run.First))
                {
                    return false;
                }

                current += length;
            }

            return true;
        }
    }

    // DirectStorage may write a physical page even when it has no title view.
    public static bool WritePhysical(
        nuint* pages,
        ulong offset,
        ReadOnlySpan<byte> data)
    {
        return WritePhysical(
            pages: pages,
            offset: offset,
            data: data,
            failure: out var _);
    }

    public static bool WritePhysical(
        nuint* pages,
        ulong offset,
        ReadOnlySpan<byte> data,
        out PhysicalPageWriteFailure failure)
    {
        failure = PhysicalPageWriteFailure.None;

        if (pages == null || offset >= PageSize)
        {
            failure = PhysicalPageWriteFailure.InvalidDestination;

            return false;
        }

        lock (Gate)
        {
            if (data.IsEmpty)
            {
                return true;
            }

            var runs = new List<PhysicalPageRun>();
            var count = (offset + (ulong)data.Length + PageSize - 1) / PageSize;

            for (ulong index = 0; index < count; index++)
            {
                var pageNumber = pages[index];

                if (!Pages.TryGetValue(
                        key: pageNumber,
                        value: out var slice))
                {
                    failure = pageNumber == 0
                        ? PhysicalPageWriteFailure.UnpublishedPage
                        : PhysicalPageWriteFailure.UnknownPage;

                    return false;
                }

                AppendRun(
                    runs: runs,
                    slice: slice);
            }

            var done = 0;

            foreach (var run in runs)
            {
                var length = run.Count * PageSize;
                var sectionOffset = run.First.Index * PageSize;

                var view = MapViewOfFile(
                    mapping: run.First.Section.DangerousGetHandle(),
                    access: 2,
                    offsetHigh: (uint)(sectionOffset >> 32),
                    offsetLow: (uint)sectionOffset,
                    length: (nuint)length);

                GC.KeepAlive(obj: run.First.Section);

                if (view == 0)
                {
                    Report(
                        function: "MapViewOfFile (storage)",
                        address: 0,
                        size: length);

                    failure = PhysicalPageWriteFailure.MappingFailed;

                    return false;
                }

                try
                {
                    if (VirtualAlloc(
                            address: view,
                            size: (nuint)length,
                            allocation: MemCommit,
                            protection: PageReadWrite)
                        == 0)
                    {
                        Report(
                            function: "VirtualAlloc (storage commit)",
                            address: (nuint)view,
                            size: length);

                        failure = PhysicalPageWriteFailure.CommitFailed;

                        return false;
                    }

                    var bytes = (int)Math.Min(
                        val1: length - offset,
                        val2: (ulong)(data.Length - done));

                    data
                        .Slice(
                            start: done,
                            length: bytes)
                        .CopyTo(
                            destination: new Span<byte>(
                                pointer: (byte*)view + (nuint)offset,
                                length: bytes));

                    done += bytes;

                    offset = 0;
                }
                finally
                {
                    _ = UnmapViewOfFile(address: view);
                }
            }

            if (done != data.Length)
            {
                failure = PhysicalPageWriteFailure.IncompleteWrite;

                return false;
            }

            return true;
        }
    }

    [LibraryImport(
         libraryName: "kernel32.dll",
         SetLastError = true), DefaultDllImportSearchPaths(paths: DllImportSearchPath.System32)]
    private static partial nint MapViewOfFile(
        nint mapping,
        uint access,
        uint offsetHigh,
        uint offsetLow,
        nuint length);

    [LibraryImport(
         libraryName: "kernel32.dll",
         SetLastError = true), DefaultDllImportSearchPaths(paths: DllImportSearchPath.System32)]
    private static partial int UnmapViewOfFile(
        nint address);

    private static void Report(
        string function,
        ulong address,
        ulong size)
    {
        var error = Marshal.GetLastPInvokeError();

        Console.Error.WriteLine(value: $"[xmem] {function} failed at 0x{address:X}, size 0x{size:X}, Win32 {error}.");
    }

    [LibraryImport(
         libraryName: "kernel32.dll",
         SetLastError = true), DefaultDllImportSearchPaths(paths: DllImportSearchPath.System32)]
    private static partial nint CreateFileMappingW(
        nint file,
        nint attributes,
        uint protection,
        uint sizeHigh,
        uint sizeLow,
        char* name);

    [LibraryImport(
         libraryName: "kernelbase.dll",
         SetLastError = true), DefaultDllImportSearchPaths(paths: DllImportSearchPath.System32)]
    private static partial nint MapViewOfFile3(
        nint mapping,
        nint process,
        nint address,
        ulong offset,
        nuint size,
        uint allocation,
        uint protection,
        nint parameters,
        uint count);

    [LibraryImport(
         libraryName: "kernelbase.dll",
         SetLastError = true), DefaultDllImportSearchPaths(paths: DllImportSearchPath.System32)]
    private static partial int UnmapViewOfFile2(
        nint process,
        nint address,
        uint flags);

    [LibraryImport(
         libraryName: "kernel32.dll",
         SetLastError = true), DefaultDllImportSearchPaths(paths: DllImportSearchPath.System32)]
    private static partial nint VirtualAlloc(
        nint address,
        nuint size,
        uint allocation,
        uint protection);

    [LibraryImport(
         libraryName: "kernel32.dll",
         SetLastError = true), DefaultDllImportSearchPaths(paths: DllImportSearchPath.System32)]
    private static partial int VirtualFree(
        nint address,
        nuint size,
        uint freeType);

    [LibraryImport(libraryName: "kernel32.dll"), DefaultDllImportSearchPaths(paths: DllImportSearchPath.System32)]
    private static partial nint GetCurrentProcess();
}
