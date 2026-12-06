// /*
//  * @file PeImage.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.PE\Parsing\PeImage.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.Text;
using IraRationis.Core.Binary;
using IraRationis.PE.Models;

namespace IraRationis.PE.Parsing;

public sealed class PeImage
{
    // PE/COFF and PE32+ header sizes and field offsets (bytes).
    private const int DosSignatureBytes = 2;

    private const int DosNtHeaderOffsetField = 0x3C;

    private const int PeSignatureBytes = 4;

    private const int CoffHeaderBytes = 20;

    private const int CoffSectionCountOffset = 2;

    private const int CoffTimestampOffset = 4;

    private const int CoffOptionalHeaderSizeOffset = 16;

    private const int CoffCharacteristicsOffset = 18;

    private const ushort Amd64Machine = 0x8664;

    private const ushort Pe32PlusMagic = 0x20B;

    private const int OptionalEntryRvaOffset = 16;

    private const int OptionalImageBaseOffset = 24;

    private const int OptionalImageSizeOffset = 56;

    private const int OptionalHeadersSizeOffset = 60;

    private const int OptionalSubsystemOffset = 68;

    private const int OptionalDllCharacteristicsOffset = 70;

    private const int OptionalStackReserveOffset = 72;

    private const int OptionalStackCommitOffset = 80;

    private const int OptionalDirectoryCountOffset = 108;

    private const int OptionalDirectoryTableOffset = 112;

    private const int DataDirectoryEntryBytes = 8;

    private const int DataDirectorySizeOffset = 4;

    private const int StandardDataDirectoryCount = 16;

    private const int SectionHeaderBytes = 40;

    private const int SectionNameBytes = 8;

    private const int SectionVirtualSizeOffset = 8;

    private const int SectionVirtualAddressOffset = 12;

    private const int SectionRawDataSizeOffset = 16;

    private const int SectionRawDataPointerOffset = 20;

    private const int SectionCharacteristicsOffset = 36;

    private readonly byte[] _data;

    private readonly DirectoryEntry[] _directories;

    private PeImage(
        byte[] data)
    {
        _data = (byte[])data.Clone();

        var bytes = _data.AsSpan();

        if (!BinaryData
                .Slice(
                    data: bytes,
                    offset: 0,
                    size: DosSignatureBytes)
                .SequenceEqual(other: "MZ"u8))
        {
            throw new InvalidDataException(message: "Missing DOS signature.");
        }

        var ntOffset = (long)BinaryData.ReadUInt32(
            data: bytes,
            offset: DosNtHeaderOffsetField);

        if (!BinaryData
                .Slice(
                    data: bytes,
                    offset: ntOffset,
                    size: PeSignatureBytes)
                .SequenceEqual(other: "PE\0\0"u8))
        {
            throw new InvalidDataException(message: "Missing PE signature.");
        }

        var fileHeaderOffset = ntOffset + PeSignatureBytes;
        var optionalHeaderOffset = fileHeaderOffset + CoffHeaderBytes;

        Machine = BinaryData.ReadUInt16(
            data: bytes,
            offset: fileHeaderOffset);

        var sectionCount = BinaryData.ReadUInt16(
            data: bytes,
            offset: fileHeaderOffset + CoffSectionCountOffset);

        Timestamp = BinaryData.ReadUInt32(
            data: bytes,
            offset: fileHeaderOffset + CoffTimestampOffset);

        var optionalSize = BinaryData.ReadUInt16(
            data: bytes,
            offset: fileHeaderOffset + CoffOptionalHeaderSizeOffset);

        Characteristics = BinaryData.ReadUInt16(
            data: bytes,
            offset: fileHeaderOffset + CoffCharacteristicsOffset);

        var optional = BinaryData.Slice(
            data: bytes,
            offset: optionalHeaderOffset,
            size: optionalSize);

        if (Machine != Amd64Machine
            || BinaryData.ReadUInt16(
                data: optional,
                offset: 0)
            != Pe32PlusMagic)
        {
            throw new InvalidDataException(message: "Expected AMD64 PE32+.");
        }

        EntryRva = BinaryData.ReadUInt32(
            data: optional,
            offset: OptionalEntryRvaOffset);

        ImageBase = BinaryData.ReadUInt64(
            data: optional,
            offset: OptionalImageBaseOffset);

        SizeOfImage = BinaryData.ReadUInt32(
            data: optional,
            offset: OptionalImageSizeOffset);

        SizeOfHeaders = BinaryData.ReadUInt32(
            data: optional,
            offset: OptionalHeadersSizeOffset);

        Subsystem = BinaryData.ReadUInt16(
            data: optional,
            offset: OptionalSubsystemOffset);

        DllCharacteristics = BinaryData.ReadUInt16(
            data: optional,
            offset: OptionalDllCharacteristicsOffset);

        StackReserve = BinaryData.ReadUInt64(
            data: optional,
            offset: OptionalStackReserveOffset);

        StackCommit = BinaryData.ReadUInt64(
            data: optional,
            offset: OptionalStackCommitOffset);

        var count = BinaryData.ReadUInt32(
            data: optional,
            offset: OptionalDirectoryCountOffset);

        if (count > (optional.Length - OptionalDirectoryTableOffset) / DataDirectoryEntryBytes)
        {
            throw new InvalidDataException(message: "Truncated directory table.");
        }

        _directories = new DirectoryEntry[Math.Min(
            val1: (int)count,
            val2: StandardDataDirectoryCount)];

        for (var index = 0; index < _directories.Length; index++)
        {
            var offset = OptionalDirectoryTableOffset + index * DataDirectoryEntryBytes;

            var rva = BinaryData.ReadUInt32(
                data: optional,
                offset: offset);

            var size = BinaryData.ReadUInt32(
                data: optional,
                offset: offset + DataDirectorySizeOffset);

            _directories[index] = new DirectoryEntry(
                Rva: rva,
                Size: size);
        }

        var sections = new List<SectionInfo>(capacity: sectionCount);

        for (var index = 0; index < sectionCount; index++)
        {
            var section = BinaryData.Slice(
                data: bytes,
                offset: optionalHeaderOffset + optionalSize + index * (long)SectionHeaderBytes,
                size: SectionHeaderBytes);

            sections.Add(
                item: new SectionInfo(
                    Name: Encoding
                        .UTF8.GetString(bytes: section[..SectionNameBytes])
                        .TrimEnd(trimChar: '\0'),
                    Rva: BinaryData.ReadUInt32(
                        data: section,
                        offset: SectionVirtualAddressOffset),
                    VirtualSize: BinaryData.ReadUInt32(
                        data: section,
                        offset: SectionVirtualSizeOffset),
                    FileOffset: BinaryData.ReadUInt32(
                        data: section,
                        offset: SectionRawDataPointerOffset),
                    FileSize: BinaryData.ReadUInt32(
                        data: section,
                        offset: SectionRawDataSizeOffset),
                    Characteristics: BinaryData.ReadUInt32(
                        data: section,
                        offset: SectionCharacteristicsOffset)));
        }

        Sections = sections.AsReadOnly();

        Imports = ParseImports(delay: false);

        DelayImports = ParseImports(delay: true);

        Exports = ParseExports();

        Tls = ParseTls();

        CodeView = ParseCodeView();
    }

    public ushort Machine
    {
        get;
    }

    public ushort Characteristics
    {
        get;
    }

    public uint Timestamp
    {
        get;
    }

    public ushort Subsystem
    {
        get;
    }

    public ushort DllCharacteristics
    {
        get;
    }

    public ulong ImageBase
    {
        get;
    }

    public uint SizeOfImage
    {
        get;
    }

    public uint EntryRva
    {
        get;
    }

    public ulong StackReserve
    {
        get;
    }

    public ulong StackCommit
    {
        get;
    }

    public uint SizeOfHeaders
    {
        get;
    }

    public IReadOnlyList<SectionInfo> Sections
    {
        get;
    }

    public IReadOnlyList<ImportModule> Imports
    {
        get;
    }

    public IReadOnlyList<ImportModule> DelayImports
    {
        get;
    }

    public IReadOnlyList<ExportInfo> Exports
    {
        get;
    }

    public TlsInfo? Tls
    {
        get;
    }

    public CodeViewInfo? CodeView
    {
        get;
    }

    public bool IsDll
    {
        get
        {
            return (Characteristics & 0x2000) != 0;
        }
    }

    public bool HasRelocations
    {
        get
        {
            return Directory(index: 5)
                    .Present
                && (Characteristics & 1) == 0;
        }
    }

    public bool HasExceptionTable
    {
        get
        {
            return Directory(index: 3)
                .Present;
        }
    }

    public bool HasLoadConfig
    {
        get
        {
            return Directory(index: 10)
                .Present;
        }
    }

    public int ImportCount
    {
        get
        {
            return Imports.Sum(selector: module => module.Entries.Count);
        }
    }

    public string SubsystemName
    {
        get
        {
            return Subsystem switch
            {
                2 => "windows-gui",
                3 => "windows-cui",
                14 => "xbox",
                17 => "xbox-code-catalog",
                var _ => "other"
            };
        }
    }

    public static PeImage Parse(
        byte[] data)
    {
        ArgumentNullException.ThrowIfNull(argument: data);

        return new PeImage(data: data);
    }

    public DirectoryEntry Directory(
        int index)
    {
        if (index < 0 || index >= _directories.Length)
        {
            return default(DirectoryEntry);
        }

        return _directories[index];
    }

    public uint? RvaToFileOffset(
        uint rva)
    {
        foreach (var section in Sections)
        {
            if (rva >= section.Rva && rva - section.Rva < section.BackedSize)
            {
                var offset = (ulong)section.FileOffset + rva - section.Rva;

                return offset < (ulong)_data.Length
                    ? (uint)offset
                    : null;
            }
        }

        return null;
    }

    private ReadOnlySpan<byte> AtRva(
        uint rva)
    {
        if (rva < SizeOfHeaders)
        {
            return BinaryData.Slice(
                data: _data,
                offset: rva,
                size: Math.Min(
                    val1: SizeOfHeaders,
                    val2: _data.Length)
                - rva);
        }

        foreach (var section in Sections)
        {
            if (rva >= section.Rva && rva - section.Rva < section.BackedSize)
            {
                var delta = rva - section.Rva;

                return BinaryData.Slice(
                    data: _data,
                    offset: (long)section.FileOffset + delta,
                    size: section.BackedSize - delta);
            }
        }

        throw new InvalidDataException(message: $"RVA 0x{rva:X} is not file-backed.");
    }

    private string NameAt(
        uint rva)
    {
        return BinaryData.ReadNullTerminatedString(data: AtRva(rva: rva));
    }

    private IReadOnlyList<ImportModule> ParseImports(
        bool delay)
    {
        var directory = Directory(
            index: delay
                ? 13
                : 1);

        if (!directory.Present)
        {
            return Array.Empty<ImportModule>();
        }

        var modules = new List<ImportModule>();

        var stride = delay
            ? 32
            : 20;

        var table = BinaryData.Slice(
            data: AtRva(rva: directory.Rva),
            offset: 0,
            size: directory.Size);

        for (var offset = 0; offset <= table.Length - stride; offset += stride)
        {
            var descriptor = table.Slice(
                start: offset,
                length: stride);

            if (descriptor.IndexOfAnyExcept(value: (byte)0) < 0)
            {
                return modules.AsReadOnly();
            }

            if (delay
                && BinaryData.ReadUInt32(
                    data: descriptor,
                    offset: 0)
                != 1)
            {
                throw new InvalidDataException(message: "Unsupported delay import VA descriptor.");
            }

            var name = BinaryData.ReadUInt32(
                data: descriptor,
                offset: delay
                    ? 4
                    : 12);

            var iat = BinaryData.ReadUInt32(
                data: descriptor,
                offset: delay
                    ? 12
                    : 16);

            var names = BinaryData.ReadUInt32(
                data: descriptor,
                offset: delay
                    ? 16
                    : 0);

            if (iat == 0 || name == 0)
            {
                throw new InvalidDataException(message: "Missing import name or IAT.");
            }

            var moduleName = NameAt(rva: name);

            var entries = ParseThunks(
                names: names == 0
                    ? iat
                    : names,
                iat: iat);

            modules.Add(
                item: new ImportModule(
                    Dll: moduleName,
                    Entries: entries));
        }

        throw new InvalidDataException(message: "Unterminated import directory.");
    }

    private IReadOnlyList<ImportEntry> ParseThunks(
        uint names,
        uint iat)
    {
        var table = AtRva(rva: names);
        var entries = new List<ImportEntry>();

        for (var index = 0; index <= table.Length - 8; index += 8)
        {
            var thunk = BinaryData.ReadUInt64(
                data: table,
                offset: index);

            if (thunk == 0)
            {
                return entries.AsReadOnly();
            }

            var slot = (ulong)iat + (uint)index;

            if (slot + 8 > SizeOfImage)
            {
                throw new InvalidDataException(message: "IAT slot outside image.");
            }

            var symbol = ParseImportSymbol(thunk: thunk);

            entries.Add(
                item: new ImportEntry(
                    Symbol: symbol,
                    IatSlotRva: (uint)slot));
        }

        throw new InvalidDataException(message: "Unterminated import thunk list.");
    }

    private ImportSymbol ParseImportSymbol(
        ulong thunk)
    {
        if ((thunk & (1UL << 63)) != 0)
        {
            return new ImportSymbol(
                Name: null,
                HintOrOrdinal: (ushort)thunk);
        }

        if (thunk > uint.MaxValue)
        {
            throw new InvalidDataException(message: "Import name RVA overflow.");
        }

        var name = AtRva(rva: (uint)thunk);

        var hint = BinaryData.ReadUInt16(
            data: name,
            offset: 0);

        var symbolName = BinaryData.ReadNullTerminatedString(data: name[2..]);

        return new ImportSymbol(
            Name: symbolName,
            HintOrOrdinal: hint);
    }

    private IReadOnlyList<ExportInfo> ParseExports()
    {
        var directory = Directory(index: 0);

        if (!directory.Present)
        {
            return Array.Empty<ExportInfo>();
        }

        var header = BinaryData.Slice(
            data: AtRva(rva: directory.Rva),
            offset: 0,
            size: directory.Size);

        if (header.Length < 40)
        {
            throw new InvalidDataException(message: "Truncated export directory.");
        }

        var ordinalBase = BinaryData.ReadUInt32(
            data: header,
            offset: 16);

        var functionCount = BinaryData.ReadUInt32(
            data: header,
            offset: 20);

        var nameCount = BinaryData.ReadUInt32(
            data: header,
            offset: 24);

        if (functionCount == 0)
        {
            return Array.Empty<ExportInfo>();
        }

        var result = new List<ExportInfo>();

        var functions = BinaryData.Slice(
            data: AtRva(
                rva: BinaryData.ReadUInt32(
                    data: header,
                    offset: 28)),
            offset: 0,
            size: functionCount * 4L);

        var names = new Dictionary<uint, string>();

        if (nameCount > 0)
        {
            var nameTable = BinaryData.Slice(
                data: AtRva(
                    rva: BinaryData.ReadUInt32(
                        data: header,
                        offset: 32)),
                offset: 0,
                size: nameCount * 4L);

            var ordinals = BinaryData.Slice(
                data: AtRva(
                    rva: BinaryData.ReadUInt32(
                        data: header,
                        offset: 36)),
                offset: 0,
                size: nameCount * 2L);

            for (var elementIndex = 0U; elementIndex < nameCount; elementIndex++)
            {
                var index = BinaryData.ReadUInt16(
                    data: ordinals,
                    offset: elementIndex * 2L);

                if (index >= functionCount)
                {
                    throw new InvalidDataException(message: "Invalid export ordinal index.");
                }

                names.TryAdd(
                    key: index,
                    value: NameAt(
                        rva: BinaryData.ReadUInt32(
                            data: nameTable,
                            offset: elementIndex * 4L)));
            }
        }

        for (var elementIndex = 0U; elementIndex < functionCount; elementIndex++)
        {
            var rva = BinaryData.ReadUInt32(
                data: functions,
                offset: elementIndex * 4L);

            if (rva == 0)
            {
                continue;
            }

            var forwarded = rva >= directory.Rva && rva < (ulong)directory.Rva + directory.Size;

            var forward = forwarded
                ? BinaryData.ReadNullTerminatedString(
                    data: BinaryData.Slice(
                        data: AtRva(rva: rva),
                        offset: 0,
                        size: (long)((ulong)directory.Rva + directory.Size - rva)))
                : null;

            result.Add(
                item: new ExportInfo(
                    Name: names.GetValueOrDefault(key: elementIndex),
                    Ordinal: checked(ordinalBase + elementIndex),
                    Rva: forwarded
                        ? null
                        : rva,
                    Forward: forward));
        }

        return result.AsReadOnly();
    }

    private TlsInfo? ParseTls()
    {
        var directory = Directory(index: 9);

        if (directory.Rva == 0)
        {
            return null;
        }

        if (directory.Size < 40)
        {
            throw new InvalidDataException(message: "Truncated TLS directory.");
        }

        var tlsDirectory = BinaryData.Slice(
            data: AtRva(rva: directory.Rva),
            offset: 0,
            size: 40);

        var virtualAddress = BinaryData.ReadUInt64(
            data: tlsDirectory,
            offset: 24);

        var callbacks = new List<uint>();

        if (virtualAddress != 0)
        {
            var array = AtRva(rva: VaToRva(virtualAddress: virtualAddress));

            for (var index = 0; index < 1024; index++)
            {
                var callback = BinaryData.ReadUInt64(
                    data: array,
                    offset: index * 8L);

                if (callback == 0)
                {
                    return new TlsInfo(
                        DirectoryRva: directory.Rva,
                        CallbacksVa: virtualAddress,
                        CallbackRvas: callbacks.AsReadOnly());
                }

                callbacks.Add(item: VaToRva(virtualAddress: callback));
            }

            throw new InvalidDataException(message: "Too many TLS callbacks.");
        }

        return new TlsInfo(
            DirectoryRva: directory.Rva,
            CallbacksVa: virtualAddress,
            CallbackRvas: callbacks.AsReadOnly());
    }

    private uint VaToRva(
        ulong virtualAddress)
    {
        if (virtualAddress < ImageBase || virtualAddress - ImageBase >= SizeOfImage)
        {
            throw new InvalidDataException(message: "VA outside image address range.");
        }

        return (uint)(virtualAddress - ImageBase);
    }

    private CodeViewInfo? ParseCodeView()
    {
        var directory = Directory(index: 6);

        if (!directory.Present)
        {
            return null;
        }

        var table = BinaryData.Slice(
            data: AtRva(rva: directory.Rva),
            offset: 0,
            size: directory.Size);

        if (table.Length % 28 != 0)
        {
            throw new InvalidDataException(message: "Truncated debug directory.");
        }

        for (var index = 0; index <= table.Length - 28; index += 28)
        {
            if (BinaryData.ReadUInt32(
                    data: table,
                    offset: index + 12)
                != 2)
            {
                continue;
            }

            var data = BinaryData.Slice(
                data: _data,
                offset: BinaryData.ReadUInt32(
                    data: table,
                    offset: index + 24),
                size: BinaryData.ReadUInt32(
                    data: table,
                    offset: index + 16));

            if (data.Length >= 24
                && data[..4]
                    .SequenceEqual(other: "RSDS"u8))
            {
                return new CodeViewInfo(
                    PdbPath: BinaryData.ReadNullTerminatedString(data: data[24..]),
                    Guid: new Guid(
                        b: data.Slice(
                            start: 4,
                            length: 16)),
                    Age: BinaryData.ReadUInt32(
                        data: data,
                        offset: 20));
            }
        }

        return null;
    }
}
