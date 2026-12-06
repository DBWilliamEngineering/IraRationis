// /*
//  * @file FoundationTests.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Runtime.Tests\Contracts\FoundationTests.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.Buffers.Binary;
using System.IO.Compression;
using Blake3;
using IraRationis.Core.Assets;
using IraRationis.Core.Configuration;
using IraRationis.Core.Configuration.Models;
using IraRationis.Game.Archives;
using IraRationis.Loader.Images;
using IraRationis.PE.Parsing;
using IraRationis.Pipeline.Conversion;

namespace IraRationis.Runtime.Tests.Contracts;

internal static class FoundationTests
{
    public static void Run()
    {
        TestArchive();

        TestCache();

        TestConfiguration();

        TestPreparation();
    }

    private static void TestArchive()
    {
        var payload = "first container"u8.ToArray();

        using var packed = new MemoryStream();

        using (var compressor = new DeflateStream(
                   stream: packed,
                   compressionLevel: CompressionLevel.Optimal,
                   leaveOpen: true))
        {
            compressor.Write(buffer: payload);
        }

        using var file = new MemoryStream();
        using var writer = new BinaryWriter(output: file);

        var name = "VS_Blit_0011aabb_Wrapped"u8.ToArray();
        var size = (uint)packed.Length + 12;

        writer.Write(buffer: "SGD5"u8);

        writer.Write(value: (byte)(name.Length + 1));

        writer.Write(buffer: name);

        writer.Write(value: (byte)0);

        writer.Write(value: (byte)0x32);

        writer.Write(value: size);

        writer.Write(value: 0x000DDCE7U);

        writer.Write(value: size);

        writer.Write(value: (uint)payload.Length);

        writer.Write(buffer: packed.ToArray());

        writer.Flush();

        var bytes = file.ToArray();

        var record = Sgd5
            .Records(file: bytes)
            .Single();

        Require(
            condition: Sgd5.IsSgd5(file: bytes),
            label: "SGD5 magic");

        Require(
            condition: record.Name == "VS_Blit_0011aabb_Wrapped" && record.Kind == 0x32,
            label: "SGD5 metadata");

        Require(
            condition: record
                .Unpack()
                ?.SequenceEqual(other: payload)
            == true,
            label: "SGD5 payload");

        Require(
            condition: !Sgd5
                .Records(file: bytes[..^1])
                .Any(),
            label: "SGD5 truncated record");

        Require(
            condition: (record with { UnpackedSize = 1 }).Unpack() is null,
            label: "SGD5 output bound");
    }

    private static void TestCache()
    {
        var root = Path.Combine(
            path1: Path.GetTempPath(),
            path2: $"irx-test-{Guid.NewGuid():N}");

        try
        {
            var cache = new ConversionCache(root: root);
            var converter = new FoundationTestsUpperConverter(version: 1);

            var first = cache.GetOrConvert(
                converter: converter,
                input: "abc"u8);

            var second = cache.GetOrConvert(
                converter: converter,
                input: "abc"u8);

            Require(
                condition: first == second && converter.Runs == 1,
                label: "Cache reuse");

            Require(
                condition: File.ReadAllText(path: first) == "ABC",
                label: "Cache payload");

            Require(
                condition: CacheKey.Create(
                    converter: converter,
                    input: "x"u8)
                != CacheKey.Create(
                    converter: new FoundationTestsUpperConverter(version: 2),
                    input: "x"u8),
                label: "Cache version");

            Require(
                condition: Hasher
                    .Hash(input: "BLAKE3"u8)
                    .ToString()
                == "f890484173e516bfd935ef3d22b912dc9738de38743993cfedf2c9473b3216a4",
                label: "BLAKE3 known vector");

            File.WriteAllText(
                path: Path.Combine(
                    path1: root,
                    path2: AssetPolicy.RootMarker),
                contents: string.Empty);

            var rejected = false;

            try
            {
                _ = new ConversionCache(
                    root: Path.Combine(
                        path1: root,
                        path2: "forbidden"));
            }
            catch (InvalidOperationException)
            {
                rejected = true;
            }

            Require(
                condition: rejected,
                label: "Repository asset guard");
        }
        finally
        {
            if (Directory.Exists(path: root))
            {
                Directory.Delete(
                    path: root,
                    recursive: true);
            }
        }
    }

    private static void TestConfiguration()
    {
        var paths = new ConfigPaths
        {
            GameDirectory = "file-game",
            CacheDirectory = "file-cache",
            TestTitles = ["file-title"]
        };

        var config = RuntimeConfig.Resolve(
            paths: paths,
            source: null,
            environment: key => key == "GAME_DIR"
                ? "env-game"
                : string.Empty);

        Require(
            condition: config.GameDirectory == "env-game" && config.CacheDirectory == "file-cache",
            label: "Config precedence");

        Require(
            condition: config.TestTitles.SequenceEqual(second: paths.TestTitles),
            label: "Config empty environment fallback");
    }

    private static void TestPreparation()
    {
        var bytes = new byte[0x400];

        bytes[0] = (byte)'M';

        bytes[1] = (byte)'Z';

        Write32(
            bytes: bytes,
            offset: 0x3C,
            value: 0x80);

        Write32(
            bytes: bytes,
            offset: 0x80,
            value: 0x4550);

        Write16(
            bytes: bytes,
            offset: 0x84,
            value: 0x8664);

        Write16(
            bytes: bytes,
            offset: 0x86,
            value: 1);

        Write16(
            bytes: bytes,
            offset: 0x94,
            value: 240);

        Write16(
            bytes: bytes,
            offset: 0x96,
            value: 0x22);

        Write16(
            bytes: bytes,
            offset: 0x98,
            value: 0x20B);

        Write32(
            bytes: bytes,
            offset: 0x98 + 16,
            value: 0x1000);

        BinaryPrimitives.WriteUInt64LittleEndian(
            destination: bytes.AsSpan(start: 0x98 + 24),
            value: 0x140000000UL);

        Write32(
            bytes: bytes,
            offset: 0x98 + 56,
            value: 0x2000);

        Write32(
            bytes: bytes,
            offset: 0x98 + 60,
            value: 0x200);

        Write16(
            bytes: bytes,
            offset: 0x98 + 68,
            value: 14);

        Write32(
            bytes: bytes,
            offset: 0x98 + 108,
            value: 16);

        ".text"u8.CopyTo(destination: bytes.AsSpan(start: 0x188));

        Write32(
            bytes: bytes,
            offset: 0x188 + 8,
            value: 0x200);

        Write32(
            bytes: bytes,
            offset: 0x188 + 12,
            value: 0x1000);

        Write32(
            bytes: bytes,
            offset: 0x188 + 16,
            value: 0x200);

        Write32(
            bytes: bytes,
            offset: 0x188 + 20,
            value: 0x200);

        Write32(
            bytes: bytes,
            offset: 0x188 + 36,
            value: 0x60000020);

        var prepared = ImagePreparation.Prepare(original: bytes);
        var patched = PeImage.Parse(data: prepared.Bytes);

        Require(
            condition: prepared.Info.EntryRva == 0x1000 && patched.EntryRva == 0 && patched.IsDll,
            label: "PE preparation");

        Require(
            condition: PeImage.Parse(data: bytes)
                .EntryRva
            == 0x1000
            && !PeImage.Parse(data: bytes)
                .IsDll,
            label: "Original image unchanged");
    }

    private static void Write16(
        byte[] bytes,
        int offset,
        ushort value)
    {
        BinaryPrimitives.WriteUInt16LittleEndian(
            destination: bytes.AsSpan(start: offset),
            value: value);
    }

    private static void Write32(
        byte[] bytes,
        int offset,
        uint value)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: bytes.AsSpan(start: offset),
            value: value);
    }

    private static void Require(
        bool condition,
        string label)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message: $"Failed: {label}");
        }
    }
}
