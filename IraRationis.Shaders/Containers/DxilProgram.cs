// /*
//  * @file DxilProgram.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Shaders\Containers\DxilProgram.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using IraRationis.Core.Binary;

namespace IraRationis.Shaders.Containers;

public sealed record DxilProgram(
    ShaderKind Kind,
    byte Major,
    byte Minor,
    uint DxilVersion,
    ReadOnlyMemory<byte> Bitcode,
    ReadOnlyMemory<byte> Prefix,
    ReadOnlyMemory<byte> Trailer)
{
    private static ReadOnlySpan<byte> LlvmBitcodeMagic
    {
        get
        {
            return [0x42, 0x43, 0xC0, 0xDE];
        }
    }

    public bool IsStandardLayout
    {
        get
        {
            return Prefix.IsEmpty && Trailer.IsEmpty;
        }
    }

    public bool HasXdat
    {
        get
        {
            return Prefix.Span.StartsWith(value: "XDAT"u8);
        }
    }

    public bool HasXbop
    {
        get
        {
            return Trailer.Span.IndexOf(value: "xbop"u8) >= 0;
        }
    }

    public static DxilProgram Parse(
        ReadOnlyMemory<byte> memory)
    {
        var data = memory.Span;

        var version = BinaryData.ReadUInt32(
            data: data,
            offset: 0);

        var size = 4L
            * BinaryData.ReadUInt32(
                data: data,
                offset: 4);

        if (size < 24 || size > data.Length)
        {
            throw new InvalidDataException(message: "Invalid DXIL program size.");
        }

        memory = memory[..(int)size];

        data = memory.Span;

        if (!data
                .Slice(
                    start: 8,
                    length: 4)
                .SequenceEqual(other: "DXIL"u8))
        {
            throw new InvalidDataException(message: "Missing DXIL magic.");
        }

        var start = 8L
            + BinaryData.ReadUInt32(
                data: data,
                offset: 16);

        var length = BinaryData.ReadUInt32(
            data: data,
            offset: 20);

        if (start < 24)
        {
            throw new InvalidDataException(message: "Invalid LLVM bitcode.");
        }

        var bitcode = BinaryData.Slice(
            data: data,
            offset: start,
            size: length);

        if (bitcode.SequenceEqual(other: "NOBC"u8))
        {
            throw new InvalidDataException(
                message: "Console DXIL contains a NOBC placeholder; native shader translation is required.");
        }

        if (!bitcode.StartsWith(value: LlvmBitcodeMagic))
        {
            throw new InvalidDataException(message: "Invalid LLVM bitcode.");
        }

        var end = (int)(start + length);

        return new DxilProgram(
            Kind: (ShaderKind)(version >> 16),
            Major: (byte)((version >> 4) & 15),
            Minor: (byte)(version & 15),
            DxilVersion: BinaryData.ReadUInt32(
                data: data,
                offset: 12),
            Bitcode: memory.Slice(
                start: (int)start,
                length: (int)length),
            Prefix: memory.Slice(
                start: 24,
                length: (int)start - 24),
            Trailer: memory[end..]);
    }
}
