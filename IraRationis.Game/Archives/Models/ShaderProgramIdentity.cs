// /*
//  * @file ShaderProgramIdentity.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Game\Archives\Models\ShaderProgramIdentity.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

/*
 * @file ShaderProgramIdentity.cs
 * @description Reads the common archive lookup key carried by cached native shader code.
 * @author Damon William
 * @date 2026-11-28
 */

using System.Buffers.Binary;

namespace IraRationis.Game.Archives.Models;

public readonly record struct ShaderProgramIdentity(
    ulong First,
    ulong Second,
    ulong Third)
{
    public const int ByteCount = 3 * sizeof(ulong);

    public static bool TryRead(
        ReadOnlySpan<byte> code,
        out ShaderProgramIdentity identity)
    {
        if (code.Length < ByteCount)
        {
            identity = default(ShaderProgramIdentity);

            return false;
        }

        identity = new ShaderProgramIdentity(
            First: BinaryPrimitives.ReadUInt64LittleEndian(source: code),
            Second: BinaryPrimitives.ReadUInt64LittleEndian(source: code[sizeof(ulong)..]),
            Third: BinaryPrimitives.ReadUInt64LittleEndian(source: code[(2 * sizeof(ulong))..]));

        return true;
    }

    public override string ToString()
    {
        Span<byte> bytes = stackalloc byte[ByteCount];

        BinaryPrimitives.WriteUInt64LittleEndian(
            destination: bytes,
            value: First);

        BinaryPrimitives.WriteUInt64LittleEndian(
            destination: bytes[sizeof(ulong)..],
            value: Second);

        BinaryPrimitives.WriteUInt64LittleEndian(
            destination: bytes[(2 * sizeof(ulong))..],
            value: Third);

        return Convert.ToHexString(bytes: bytes);
    }
}
