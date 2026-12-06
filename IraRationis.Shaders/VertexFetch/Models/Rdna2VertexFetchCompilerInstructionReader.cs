// /*
//  * @file Rdna2VertexFetchCompilerInstructionReader.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Shaders\VertexFetch\Models\Rdna2VertexFetchCompilerInstructionReader.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

namespace IraRationis.Shaders.VertexFetch.Models;

internal ref struct Rdna2VertexFetchCompilerInstructionReader(
    ReadOnlySpan<byte> code)
{
    private readonly ReadOnlySpan<byte> _code = code;

    private int _offset;

    public uint Read()
    {
        var result = Rdna2VertexFetchCompiler.Word(
            data: _code,
            offset: _offset);

        _offset += 4;

        return result;
    }

    public ReadOnlySpan<byte> ReadBytes(
        int length)
    {
        if ((uint)length > (uint)(_code.Length - _offset))
        {
            throw new InvalidDataException(message: "Truncated shader instruction sequence.");
        }

        var bytes = _code.Slice(
            start: _offset,
            length: length);

        _offset += length;

        return bytes;
    }

    public void Expect(
        string operation,
        scoped ReadOnlySpan<uint> words)
    {
        foreach (var expected in words)
        {
            var offset = _offset;
            var actual = Read();

            if (actual != expected)
            {
                throw new NotSupportedException(
                    message: $"{operation}: unexpected word 0x{actual:X8} at 0x{offset:X}.");
            }
        }
    }

    public void SkipPrologue()
    {
        // VOP3 opcode 0x180 is VOP1 v_nop. The encoded operands can
        // include one literal DWORD, even though v_nop does not use it.
        while (_offset <= _code.Length - 8
               && (Rdna2VertexFetchCompiler.Word(
                       data: _code,
                       offset: _offset)
                   & 0xffff0000U)
               == 0xd5800000U)
        {
            _ = Read();

            var operands = Read();

            if ((operands & 511U) == 255 || ((operands >> 9) & 511U) == 255 || ((operands >> 18) & 511U) == 255)
            {
                _ = Read();
            }
        }

        if (_offset <= _code.Length - 4
            && (Rdna2VertexFetchCompiler.Word(
                    data: _code,
                    offset: _offset)
                & 0xffff0000U)
            == 0xbfa00000U)
        {
            _ = Read(); // s_inst_prefetch: no architectural shader result.
        }
    }

    public void End()
    {
        Expect(
            operation: "endpgm",
            words: [0xbf810000]);

        while (_offset < _code.Length)
        {
            Expect(
                operation: "post-termination padding",
                words: [0xbf9f0000]);
        }
    }
}
