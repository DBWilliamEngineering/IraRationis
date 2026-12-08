using System.Buffers.Binary;
using System.Text;

namespace IraRationis.Shaders.Containers;

internal static class ShaderSignatureContracts
{
    internal static void Verify()
    {
        var data = new byte[96];
        Write(data, 0, 2);
        Write(data, 4, 8);
        WriteElement(data, 8, 72, 1, 0);
        WriteElement(data, 40, 84, 0, 1);
        Encoding.ASCII.GetBytes("SV_Position\0").CopyTo(data, 72);
        Encoding.ASCII.GetBytes("TEXCOORD\0").CopyTo(data, 84);
        (string Name, uint Index, uint System, uint Component, uint Register, uint Mask)[] expected =
            [("TEXCOORD", 0, 0, 3, 1, 15), ("SV_Position", 0, 1, 3, 0, 15)];
        var signature = ShaderSignature.Read(data);
        if (!ShaderSignature.Matches(signature, expected))
        {
            throw new InvalidOperationException("Reordered shader signature rejected.");
        }
        var reversed = (byte[])data.Clone();
        data.AsSpan(8, 32).CopyTo(reversed.AsSpan(40));
        data.AsSpan(40, 32).CopyTo(reversed.AsSpan(8));
        if (!ShaderSignature.Matches(ShaderSignature.Read(reversed), expected))
        {
            throw new InvalidOperationException("Reordered signature records rejected.");
        }
        var changed = (byte[])data.Clone();
        Write(changed, 40 + 28, 1);
        if (ShaderSignature.Matches(ShaderSignature.Read(changed), expected))
        {
            throw new InvalidOperationException("Unsupported precision admitted.");
        }
        changed = (byte[])data.Clone();
        Write(changed, 40 + 20, 0);
        ExpectRefused(changed);
        changed = (byte[])data.Clone();
        Write(changed, 40 + 4, 8);
        ExpectRefused(changed);
        changed = (byte[])data.Clone();
        changed[8 + 24] = 0;
        ExpectRefused(changed);
        changed = (byte[])data.Clone();
        changed.AsSpan(84).Fill((byte)'X');
        ExpectRefused(changed);
        ExpectRefused(data[..39]);
        Console.WriteLine("Extended shader signatures: register mapping, record order, bounds and precision contracts passed.");
    }

    private static void WriteElement(byte[] data, int offset, uint name, uint system, uint register)
    {
        Write(data, offset + 4, name);
        Write(data, offset + 12, system);
        Write(data, offset + 16, 3);
        Write(data, offset + 20, register);
        data[offset + 24] = 15;
    }

    private static void Write(byte[] data, int offset, uint value)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(offset), value);
    }

    private static void ExpectRefused(byte[] data)
    {
        try
        {
            _ = ShaderSignature.Read(data);
        }
        catch (Exception exception) when (exception is InvalidDataException or NotSupportedException)
        {
            return;
        }
        throw new InvalidOperationException("Malformed shader signature admitted.");
    }
}
