/*
 * @file ShaderProgramIdentity.cs
 * @description Reads the common archive lookup key carried by cached native shader code.
 * @author Damon William
 * @date 2026-11-28
 */

using System.Buffers.Binary;

namespace IraRationis.Game.Archives.Models;

public readonly record struct ShaderProgramIdentity(ulong First, ulong Second, ulong Third)
{
    public const int ByteCount = 3 * sizeof(ulong);

    public static bool TryRead(ReadOnlySpan<byte> code, out ShaderProgramIdentity identity)
    {
        if (code.Length < ByteCount)
        {
            identity = default;

            return false;
        }

        identity = new ShaderProgramIdentity(BinaryPrimitives.ReadUInt64LittleEndian(code),
            BinaryPrimitives.ReadUInt64LittleEndian(code[sizeof(ulong)..]),
            BinaryPrimitives.ReadUInt64LittleEndian(code[(2 * sizeof(ulong))..]));

        return true;
    }

    public override string ToString()
    {
        Span<byte> bytes = stackalloc byte[ByteCount];
        BinaryPrimitives.WriteUInt64LittleEndian(bytes, First);
        BinaryPrimitives.WriteUInt64LittleEndian(bytes[sizeof(ulong)..], Second);
        BinaryPrimitives.WriteUInt64LittleEndian(bytes[(2 * sizeof(ulong))..], Third);

        return Convert.ToHexString(bytes);
    }
}
