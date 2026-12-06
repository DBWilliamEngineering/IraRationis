// /*
//  * @file PersistentLocalStorageServiceTests.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Runtime.Tests\RuntimeServices\PersistentLocalStorageServiceTests.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.Runtime.InteropServices;
using System.Text;
using IraRationis.HLE.Runtime.Services;
using IraRationis.HLE.Runtime.Services.Storage;
using IraRationis.HLE.Runtime.Services.Storage.Models;
using IraRationis.HLE.Runtime.Services.Storage.PersistentLocalStorageService;

namespace IraRationis.Runtime.Tests.RuntimeServices;

internal static unsafe class PersistentLocalStorageServiceTests
{
    internal static void Run()
    {
        Require(
            condition: Marshal.SizeOf<PersistentStorageSpaceInfo>() == 32
            && Marshal.OffsetOf<PersistentStorageSpaceInfo>(
                fieldName: nameof(PersistentStorageSpaceInfo.AvailableFreeBytes))
            == 0
            && Marshal.OffsetOf<PersistentStorageSpaceInfo>(
                fieldName: nameof(PersistentStorageSpaceInfo.TotalFreeBytes))
            == 8
            && Marshal.OffsetOf<PersistentStorageSpaceInfo>(fieldName: nameof(PersistentStorageSpaceInfo.UsedBytes))
            == 16
            && Marshal.OffsetOf<PersistentStorageSpaceInfo>(fieldName: nameof(PersistentStorageSpaceInfo.TotalBytes))
            == 24,
            message: "Persistent storage space information must retain its four-uint64 native ABI.");

        PathBuffersAndInterfaceOwnership();
        FilesPersistAndSpaceReflectsOwnedContents();
        UsageTraversalHasAnExplicitBound();
        FilesystemFailureDoesNotPublishAPartialPath();

        Console.WriteLine(
            value: "Authored persistent local storage path, space, lifetime, and bounded traversal contracts passed.");
    }

    private static void PathBuffersAndInterfaceOwnership()
    {
        using var fixture = new PersistentStorageFixture();

        var directory = Path.Combine(
            path1: fixture.DirectoryPath,
            path2: "persistent-\u03A9");

        var service = new PersistentLocalStorageService(
            directory: directory,
            trace: new RuntimeServiceTrace(writer: TextWriter.Null));

        Require(
            condition: service.TryQuery(
                requestedInterface: PersistentLocalStorageService.InterfaceId,
                address: out var address),
            message: "The known persistent storage interface must resolve.");

        Require(
            condition: !service.TryQuery(
                requestedInterface: Guid.Empty,
                address: out var unknownAddress)
            && unknownAddress == 0,
            message: "Unknown provider interfaces must remain unsupported.");

        var methods = *(nint**)address;
        var getSize = (delegate* unmanaged[Stdcall]<nint, nuint*, int>)methods[3];
        var getPath = (delegate* unmanaged[Stdcall]<nint, nuint, byte*, nuint*, int>)methods[4];
        nuint required = 0;

        Require(
            condition: getSize(
                address,
                null)
            == RuntimeServiceResult.InvalidArgument
            && getSize(
                address,
                &required)
            == RuntimeServiceResult.Success,
            message: "Path-size queries must reject null outputs and report their required byte count.");

        var expectedPath = Path.GetFullPath(path: directory) + Path.DirectorySeparatorChar;

        Require(
            condition: required == (nuint)Encoding.UTF8.GetByteCount(s: expectedPath) + 1,
            message: "Path sizes must include the UTF-8 bytes and terminating NUL.");

        var buffer = new byte[checked((int)required + 16)];

        Array.Fill(
            array: buffer,
            value: (byte)0xA5);

        fixed (byte* storage = buffer)
        {
            nuint used = 99;

            Require(
                condition: getPath(
                    address,
                    required - 1,
                    storage + 8,
                    &used)
                == RuntimeServiceResult.Failure
                && used == 0
                && buffer.All(predicate: value => value == 0xA5),
                message: "A short Xbox path buffer must return E_FAIL without a partial path or canary overwrite.");

            Require(
                condition: getPath(
                    address,
                    required,
                    null,
                    &used)
                == RuntimeServiceResult.InvalidArgument
                && getPath(
                    address,
                    required,
                    storage + 8,
                    &used)
                == RuntimeServiceResult.Success
                && used == required,
                message: "Path retrieval must reject null buffers and accept exactly the advertised capacity.");

            Require(
                condition: buffer
                    .AsSpan(
                        start: 0,
                        length: 8)
                    .IndexOfAnyExcept(value: (byte)0xA5)
                < 0
                && buffer
                    .AsSpan(start: 8 + (int)required)
                    .IndexOfAnyExcept(value: (byte)0xA5)
                < 0
                && buffer[8 + (int)required - 1] == 0
                && Encoding.UTF8.GetString(
                    bytes: buffer,
                    index: 8,
                    count: (int)required - 1)
                == expectedPath,
                message: "The service must publish only the exact NUL-terminated path within the caller's buffer.");

            Require(
                condition: getPath(
                    address,
                    required,
                    storage + 8,
                    null)
                == RuntimeServiceResult.Success,
                message: "The title's observed null path-used pointer must remain valid.");
        }

        var queryInterface = (delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)methods[0];
        var unknownInterface = Guid.Empty;
        nint queried = 123;

        Require(
            condition: queryInterface(
                address,
                &unknownInterface,
                &queried)
            == RuntimeServiceResult.NoInterface
            && queried == 0,
            message: "IUnknown queries must not manufacture support for unrelated interfaces.");

        var release = (delegate* unmanaged[Stdcall]<nint, uint>)methods[2];
        _ = release(address);
        _ = release(address);

        Require(
            condition: getSize(
                address,
                &required)
            == RuntimeServiceResult.Success,
            message: "The service anchor must keep cached title pointers valid after guest releases.");

        byte authoredAsyncBlock = 0;
        var prompt = (delegate* unmanaged[Stdcall]<nint, ulong, nint, int>)methods[6];
        var promptResult = (delegate* unmanaged[Stdcall]<nint, nint, int>)methods[7];

        Require(
            condition: prompt(
                address,
                1024,
                (nint)(&authoredAsyncBlock))
            == RuntimeServiceResult.NotImplemented
            && promptResult(
                address,
                (nint)(&authoredAsyncBlock))
            == RuntimeServiceResult.NotImplemented,
            message: "Unsupported storage UI must return failure without promising an asynchronous completion.");
    }

    private static void FilesPersistAndSpaceReflectsOwnedContents()
    {
        using var fixture = new PersistentStorageFixture();

        var directory = Path.Combine(
            path1: fixture.DirectoryPath,
            path2: "persistent");

        var trace = new RuntimeServiceTrace(writer: TextWriter.Null);

        var service = new PersistentLocalStorageService(
            directory: directory,
            trace: trace,
            capacityBytes: 65536);

        File.WriteAllBytes(
            path: Path.Combine(
                path1: directory,
                path2: "cache.bin"),
            bytes: [1, 2, 3]);

        Directory.CreateDirectory(
            path: Path.Combine(
                path1: directory,
                path2: "nested"));

        File.WriteAllBytes(
            path: Path.Combine(
                path1: directory,
                path2: "nested",
                path3: "cache.bin"),
            bytes: [4, 5, 6, 7, 8]);

        var reopened = new PersistentLocalStorageService(
            directory: directory,
            trace: trace,
            capacityBytes: 65536);

        Require(
            condition: File
                .ReadAllBytes(
                    path: Path.Combine(
                        path1: directory,
                        path2: "cache.bin"))
                .SequenceEqual(other: new byte[] { 1, 2, 3 }),
            message: "Recreating a storage service must preserve existing title contents.");

        Require(
            condition: reopened.TryQuery(
                requestedInterface: PersistentLocalStorageService.InterfaceId,
                address: out var address),
            message: "Reopened storage must resolve.");

        var getSpace = (delegate* unmanaged[Stdcall]<nint, PersistentStorageSpaceInfo*, int>)(*(nint**)address)[5];
        var space = default(PersistentStorageSpaceInfo);

        Require(
            condition: getSpace(
                address,
                null)
            == RuntimeServiceResult.InvalidArgument
            && getSpace(
                address,
                &space)
            == RuntimeServiceResult.Success,
            message: "Space queries must reject null output and report the actual owned directory.");

        Require(
            condition: space.UsedBytes == 8
            && space.TotalBytes == 65536
            && space.AvailableFreeBytes <= space.TotalFreeBytes
            && space.TotalFreeBytes <= space.TotalBytes - space.UsedBytes,
            message:
            "Space results must include nested title files and respect the reported capacity and host availability.");

        var overCapacity = new PersistentStorageDirectory(
            directory: directory,
            capacityBytes: 4).ReadSpaceInfo();

        Require(
            condition: overCapacity.UsedBytes == 8
            && overCapacity.AvailableFreeBytes == 0
            && overCapacity.TotalFreeBytes == 0,
            message:
            "External writes beyond an advisory capacity must be visible as usage, without unsigned free-space underflow.");

        GC.KeepAlive(obj: service);
    }

    private static void UsageTraversalHasAnExplicitBound()
    {
        using var fixture = new PersistentStorageFixture();

        Directory.CreateDirectory(
            path: Path.Combine(
                path1: fixture.DirectoryPath,
                path2: "first"));

        Directory.CreateDirectory(
            path: Path.Combine(
                path1: fixture.DirectoryPath,
                path2: "second"));

        Directory.CreateDirectory(
            path: Path.Combine(
                path1: fixture.DirectoryPath,
                path2: "third"));

        var directory = new PersistentStorageDirectory(
            directory: fixture.DirectoryPath,
            maximumEntries: 2);

        var rejected = false;

        try
        {
            _ = directory.ReadSpaceInfo();
        }
        catch (IOException)
        {
            rejected = true;
        }

        Require(
            condition: rejected,
            message:
            "The storage usage bound must count directories as well as files and reject incomplete snapshots.");
    }

    private static void FilesystemFailureDoesNotPublishAPartialPath()
    {
        using var fixture = new PersistentStorageFixture();

        var directory = Path.Combine(
            path1: fixture.DirectoryPath,
            path2: "blocked");

        var service = new PersistentLocalStorageService(
            directory: directory,
            trace: new RuntimeServiceTrace(writer: TextWriter.Null));

        Require(
            condition: service.TryQuery(
                requestedInterface: PersistentLocalStorageService.InterfaceId,
                address: out var address),
            message: "Authored blocked storage must resolve.");

        Directory.Delete(path: directory);

        File.WriteAllText(
            path: directory,
            contents: "authored obstruction");

        var getPath = (delegate* unmanaged[Stdcall]<nint, nuint, byte*, nuint*, int>)(*(nint**)address)[4];
        Span<byte> buffer = stackalloc byte[1024];
        buffer.Fill(value: 0xA5);

        fixed (byte* output = buffer)
        {
            nuint used = 99;

            Require(
                condition: getPath(
                    address,
                    (nuint)buffer.Length,
                    output,
                    &used)
                < 0
                && used == 0
                && buffer.IndexOfAnyExcept(value: (byte)0xA5) < 0,
                message: "A filesystem failure must remain an HRESULT failure with no partial path publication.");
        }
    }

    private static void Require(
        bool condition,
        string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message: message);
        }
    }
}
