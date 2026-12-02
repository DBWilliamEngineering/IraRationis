/*
 * @file NativeBindingMetadata.cs
 * @description Reads shader root entries and resource records from archive or cached pipeline metadata.
 * @author Damon William
 * @date 2026-12-02
 *
 * SPDX-License-Identifier: GPL-3.0-or-later
 * Format research: VIctory-xmem f7f03601, native.rs; independently checked against IRX captures.
 */

using System.Buffers.Binary;
using IraRationis.Shaders.Native.Models;

namespace IraRationis.Shaders.Native;

public static class NativeBindingMetadata
{
    private const int ResourceBytes = 20;
    private const int RootEntryBytes = 20;
    private const int RootTableDwordOffset = 4;
    private const int RootRegisterCountOffset = 8;
    private const int RootRegisterOffset = 12;
    private const int RootUserDataOffset = 16;
    private const int RootSlotOffset = 17;
    private const int CachedRecordBytes = 32;
    private const int MaximumResources = 65536;

    private static uint Word(ReadOnlySpan<byte> bytes, int offset)
    {
        return BinaryPrimitives.ReadUInt32LittleEndian(bytes[offset..]);
    }

    private static NativeResourceBinding ReadResource(ReadOnlySpan<byte> words)
    {
        var tag = Word(words, 0);
        var location = Word(words, 16);
        var kind = tag & 255U;
        var root = (tag >> 8) & 255U;
        var width = (byte)(location & 255U);

        if (tag >> 16 != 0 || location >> 24 != 0 || kind > 3 || root is not (0 or 1 or 3 or 4) ||
            width is not (4 or 8))
        {
            throw new InvalidDataException("Unrecognized native binding record.");
        }

        return new NativeResourceBinding(kind, root, Word(words, 4), Word(words, 8), Word(words, 12),
            width, (byte)((location >> 8) & 255U), (byte)((location >> 16) & 255U));
    }

    public static NativeResourceBinding[] ReadArchiveResources(ReadOnlySpan<byte> table)
    {
        if (table.Length % ResourceBytes != 0 || table.Length / ResourceBytes > MaximumResources)
        {
            throw new InvalidDataException("Invalid native resource table extent.");
        }

        var result = new NativeResourceBinding[table.Length / ResourceBytes];

        for (var index = 0; index < result.Length; index++)
        {
            result[index] = ReadResource(table.Slice(index * ResourceBytes, ResourceBytes));
        }

        return result;
    }

    public static NativeRootBinding[] ReadArchiveRoots(ReadOnlySpan<byte> layout)
    {
        if (layout.Length % RootEntryBytes != 0 || layout.Length / RootEntryBytes > MaximumResources)
        {
            throw new InvalidDataException("Invalid native shader root layout extent.");
        }

        var roots = new NativeRootBinding[layout.Length / RootEntryBytes];

        for (var index = 0; index < roots.Length; index++)
        {
            var entry = layout.Slice(index * RootEntryBytes, RootEntryBytes);
            roots[index] = new NativeRootBinding(Word(entry, 0), Word(entry, RootTableDwordOffset),
                Word(entry, RootRegisterCountOffset), Word(entry, RootRegisterOffset),
                entry[RootUserDataOffset], entry[RootSlotOffset]);
        }

        return roots;
    }

    // Cached graphics metadata (version 2) and compute metadata (version 0x403).
    // The cached code may have allocation padding; its declared program extent must fit.
    // View declarations and hashes are recognized separately, never mistaken for resources.
    public static NativeResourceBinding[] ReadCachedResources(ReadOnlySpan<byte> metadata, int codeBytes)
    {
        if (metadata.Length < 16 || codeBytes <= 0 || (codeBytes & 3) != 0)
        {
            throw new InvalidDataException("Missing cached stage metadata or code.");
        }

        var version = Word(metadata, 0);
        var header = version switch { 2U => 16, 0x403U => 24, _ => 0 };
        var bias = header - 4;

        if (header == 0 || metadata.Length < header || (ulong)Word(metadata, 4) + (uint)bias != (ulong)metadata.Length
            ||
            (metadata.Length - header) % CachedRecordBytes != 0 ||
            (metadata.Length - header) / CachedRecordBytes > MaximumResources ||
            Word(metadata, 8) == 0 || (ulong)Word(metadata, 8) * 4 > (ulong)codeBytes || metadata[header - 4] != 0x40)
        {
            throw new InvalidDataException("Unrecognized cached shader metadata header.");
        }

        var result = new List<NativeResourceBinding>();
        var hashSeen = false;

        for (var offset = header; offset < metadata.Length; offset += CachedRecordBytes)
        {
            var record = metadata.Slice(offset, CachedRecordBytes);

            if (hashSeen)
            {
                throw new InvalidDataException("Data after cached shader identity record.");
            }

            switch (Word(record, 0))
            {
                case 0x41:
                    result.Add(ReadResource(record.Slice(4, ResourceBytes)));

                    break;

                case 0x42:
                    break;

                case 0x43:
                    hashSeen = true;

                    break;

                default:
                    throw new InvalidDataException("Unrecognized cached shader record tag.");
            }
        }

        if (!hashSeen || result.Count != metadata[header - 2])
        {
            throw new InvalidDataException("Cached resource count or identity record mismatch.");
        }

        return result.ToArray();
    }

    public static bool TryFindUnique(ReadOnlySpan<NativeResourceBinding> bindings, uint kind, uint register,
        uint rootKind, out NativeResourceBinding result)
    {
        result = default;
        var found = false;

        foreach (var candidate in bindings)
        {
            if (candidate.Kind != kind || candidate.Register != register || candidate.RootKind != rootKind)
            {
                continue;
            }

            if (found)
            {
                result = default;

                return false;
            }

            result = candidate;
            found = true;
        }

        return found;
    }
}
