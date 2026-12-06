// /*
//  * @file LoadedImage.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Loader\Images\LoadedImage.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.Buffers.Binary;
using System.ComponentModel;
using System.Runtime.InteropServices;
using IraRationis.Core.Assets;
using IraRationis.Loader.Images.Models;
using IraRationis.Loader.Imports;
using IraRationis.Loader.Imports.Models;
using IraRationis.Loader.Memory;
using IraRationis.Loader.Threads;
using IraRationis.PE.Models;
using IraRationis.PE.Parsing;

namespace IraRationis.Loader.Images;

public sealed unsafe class LoadedImage
{
    private readonly nint _module;

    private bool _bound;

    private LoadedImage(
        nint module,
        string path,
        PreparedImage prepared)
    {
        _module = module;

        Path = path;

        Info = prepared.Info;

        OriginalHash = prepared.OriginalHash;
    }

    public nuint BaseAddress
    {
        get
        {
            return (nuint)_module;
        }
    }

    public PeImage Info
    {
        get;
    }

    public string Path
    {
        get;
    }

    public string OriginalHash
    {
        get;
    }

    public static LoadedImage Load(
        PreparedImage prepared,
        string directory)
    {
        if (!OperatingSystem.IsWindows() || RuntimeInformation.ProcessArchitecture != Architecture.X64)
        {
            throw new PlatformNotSupportedException(message: "Native title mapping requires Windows x64.");
        }

        var folder = AssetPolicy.EnsureOutsideRepository(path: directory);

        Directory.CreateDirectory(path: folder);

        var path = System.IO.Path.Combine(
            path1: folder,
            path2: prepared.FileName);

        if (!File.Exists(path: path)
            || !File
                .ReadAllBytes(path: path)
                .AsSpan()
                .SequenceEqual(other: prepared.Bytes))
        {
            var temporary = path
                + "."
                + Guid
                    .NewGuid()
                    .ToString(format: "N")
                + ".tmp";

            try
            {
                File.WriteAllBytes(
                    path: temporary,
                    bytes: prepared.Bytes);

                File.Move(
                    sourceFileName: temporary,
                    destFileName: path,
                    overwrite: true);
            }
            finally
            {
                File.Delete(path: temporary);
            }
        }

        var module = WindowsNative.LoadLibraryExW(
            name: path,
            file: 0,
            flags: 0x800);

        if (module == 0)
        {
            throw new Win32Exception(
                error: Marshal.GetLastPInvokeError(),
                message: $"Cannot map {path}");
        }

        var image = new LoadedImage(
            module: module,
            path: path,
            prepared: prepared);

        try
        {
            if (!image.Info.IsDll)
            {
                var count = TlsRedirector.Redirect(
                    address: image.BaseAddress,
                    info: image.Info);

                Console.WriteLine(value: $"TLS loads redirected: {count}");
            }
        }
        catch
        {
            _ = WindowsNative.FreeLibrary(module: module);

            throw;
        }

        return image;
    }

    public nuint? Export(
        ImportSymbol symbol)
    {
        // Do not ask the OS to resolve a forwarded title export: it might load
        // an unprepared DLL outside the title resolver's search policy.
        var export = Info.Exports.FirstOrDefault(
            predicate: item => symbol.Name is { } name
                ? string.Equals(
                    a: item.Name,
                    b: name,
                    comparisonType: StringComparison.Ordinal)
                : item.Ordinal == symbol.HintOrOrdinal);

        if (export?.Rva is { } rva)
        {
            return AddressAt(
                rva: rva,
                size: 1);
        }

        return null;
    }

    public BindReport BindImports(
        IImportResolver resolver,
        UnimplementedPolicy policy)
    {
        if (_bound)
        {
            throw new InvalidOperationException(message: "Image imports already bound.");
        }

        var missing = new List<MissingImport>();
        var slots = new List<(uint Rva, nuint Address)>();
        var hle = 0;
        var host = 0;
        var title = 0;

        foreach (var module in Info.Imports.Concat(second: Info.DelayImports))
        {
            foreach (var entry in module.Entries)
            {
                var resolution = resolver.Resolve(
                    dll: module.Dll,
                    symbol: entry.Symbol);

                if (resolution is not { Address: not 0 } found)
                {
                    missing.Add(
                        item: new MissingImport(
                            Dll: module.Dll,
                            Symbol: entry.Symbol.ToString(),
                            SlotRva: entry.IatSlotRva));

                    continue;
                }

                switch (found.Provenance)
                {
                    case ImportProvenance.Hle:

                        hle++;

                        break;

                    case ImportProvenance.Host:

                        host++;

                        break;

                    case ImportProvenance.Title:

                        title++;

                        break;
                }

                slots.Add(item: (entry.IatSlotRva, found.Address));
            }
        }

        if (missing.Count > 0)
        {
            var thunks = new ImportThunks(count: missing.Count);

            foreach (var import in missing)
            {
                slots.Add(
                    item: (import.SlotRva, thunks.Emit(
                        import: import,
                        policy: policy)));
            }

            thunks.Seal();
        }

        var bytes = new byte[8];

        foreach ((var rva, var address) in slots)
        {
            var slot = AddressAt(
                rva: rva,
                size: 8);

            BinaryPrimitives.WriteUInt64LittleEndian(
                destination: bytes,
                value: address);

            ExecutableMemory.Write(
                address: (nint)slot,
                data: bytes,
                executable: false);
        }

        _bound = true;

        return new BindReport(
            Hle: hle,
            Host: host,
            Title: title,
            Missing: missing);
    }

    public void Notify(
        uint reason,
        bool dllMain)
    {
        EnsureBound();

        if (Info.Tls is { } tls)
        {
            foreach (var rva in tls.CallbackRvas)
            {
                var callback = (delegate* unmanaged[Stdcall]<nint, uint, nint, void>)ExecutableAddressAt(rva: rva);

                callback(
                    _module,
                    reason,
                    0);
            }
        }

        if (dllMain && Info.IsDll && Info.EntryRva != 0)
        {
            var entry = (delegate* unmanaged[Stdcall]<nint, uint, nint, int>)ExecutableAddressAt(rva: Info.EntryRva);

            var result = entry(
                _module,
                reason,
                0);

            if (reason == 1 && result == 0)
            {
                throw new InvalidOperationException(message: $"DllMain failed: {Path}");
            }
        }
    }

    public uint ExecuteEntry()
    {
        EnsureBound();

        if (Info.IsDll || Info.EntryRva == 0)
        {
            throw new InvalidOperationException(message: "Expected an executable with an entry point.");
        }

        var entry = (delegate* unmanaged[Stdcall]<nint, uint>)ExecutableAddressAt(rva: Info.EntryRva);

        return entry(0);
    }

    private nuint AddressAt(
        uint rva,
        uint size)
    {
        if ((ulong)rva + size > Info.SizeOfImage)
        {
            throw new InvalidDataException(message: "Address exceeds mapped image.");
        }

        return BaseAddress + rva;
    }

    private nuint ExecutableAddressAt(
        uint rva)
    {
        if (!Info.Sections.Any(
                predicate: section =>
                    (section.Characteristics & 0x20000000) != 0
                    && rva >= section.Rva
                    && (ulong)rva - section.Rva < section.VirtualSize))
        {
            throw new InvalidDataException(message: $"Entry point 0x{rva:X} is not executable.");
        }

        return AddressAt(
            rva: rva,
            size: 1);
    }

    private void EnsureBound()
    {
        if (!_bound)
        {
            throw new InvalidOperationException(message: "Bind imports before entering title code.");
        }
    }
}
