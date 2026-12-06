// /*
//  * @file Program.cs
//  * @path D:\Projects\Emulator\IraRationis\tests\storage-contract\Program.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.IO.Compression;
using IraRationis.HLE.Storage;

static void Require(
    bool condition,
    string name)
{
    if (!condition)
    {
        throw new InvalidOperationException(message: name);
    }

    Console.WriteLine(value: $"PASS: {name}");
}

static byte[] Compress(
    byte[] data)
{
    using var memory = new MemoryStream();

    using (var stream = new ZLibStream(
               stream: memory,
               compressionLevel: CompressionLevel.Optimal,
               leaveOpen: true))
    {
        stream.Write(buffer: data);
    }

    return memory.ToArray();
}

Require(
    condition: DirectStoragePayload.IsRawLengthValid(
        source: 8,
        destination: 8,
        strict: true),
    name: "raw exact length");

Require(
    condition: !DirectStoragePayload.IsRawLengthValid(
        source: 8,
        destination: 16,
        strict: true),
    name: "raw short rejected");

Require(
    condition: !DirectStoragePayload.IsRawLengthValid(
        source: 16,
        destination: 8,
        strict: false),
    name: "raw overflow rejected");

Require(
    condition: DirectStoragePayload.IsRawLengthValid(
        source: 8,
        destination: 16,
        strict: false),
    name: "legacy short raw accepted");

var expected = Enumerable
    .Range(
        start: 0,
        count: 4096)
    .Select(selector: value => (byte)(value & 255))
    .ToArray();

var compressed = Compress(data: expected);
var exact = new byte[expected.Length];

Require(
    condition: DirectStoragePayload.TryInflate(
        source: compressed,
        destination: exact,
        strict: true,
        written: out var exactWritten)
    && exactWritten == expected.Length
    && exact
        .AsSpan()
        .SequenceEqual(other: expected),
    name: "exact zlib output");

var staging = new byte[compressed.Length + 12];

staging
    .AsSpan()
    .Fill(value: 0xff);

compressed
    .AsSpan()
    .CopyTo(destination: staging.AsSpan(start: 4));

var stagedSource = new ArraySegment<byte>(
    array: staging,
    offset: 4,
    count: compressed.Length);

Require(
    condition: DirectStoragePayload.TryInflate(
        source: stagedSource,
        destination: exact,
        strict: true,
        written: out var stagedWritten)
    && stagedWritten == expected.Length
    && exact
        .AsSpan()
        .SequenceEqual(other: expected),
    name: "exact zlib from a staged segment");

var longer = new byte[expected.Length + 64];

Require(
    condition: !DirectStoragePayload.TryInflate(
        source: compressed,
        destination: longer,
        strict: true,
        written: out var _),
    name: "short zlib rejected");

Require(
    condition: DirectStoragePayload.TryInflate(
        source: compressed,
        destination: longer,
        strict: false,
        written: out var shortWritten)
    && shortWritten == expected.Length,
    name: "legacy short zlib accepted");

Require(
    condition: !DirectStoragePayload.TryInflate(
        source: compressed,
        destination: new byte[expected.Length - 1],
        strict: true,
        written: out var _),
    name: "zlib overflow rejected");

Require(
    condition: !DirectStoragePayload.TryInflate(
        source: [255, 255, 255, 255],
        destination: exact,
        strict: true,
        written: out var _),
    name: "invalid zlib rejected");

Console.WriteLine(value: "Storage contract checks passed.");
