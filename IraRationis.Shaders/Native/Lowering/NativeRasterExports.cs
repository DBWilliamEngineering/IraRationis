namespace IraRationis.Shaders.Native.Lowering;

/// <summary>Explicit authored stage interface. Each full-width EXP writes four separate SSA
/// architectural output slots at the instruction, not at endpgm. No guest metadata is inferred.</summary>
internal sealed class NativeRasterExports
{
    private readonly int[] _targets;

    internal NativeRasterExports(ReadOnlySpan<int> targets)
    {
        if (targets.IsEmpty || targets.Length > 8)
        {
            throw new ArgumentException("Invalid raster export interface.");
        }
        _targets = targets.ToArray();
        for (var index = 0; index < _targets.Length; index++)
        {
            if (_targets[index] is < 0 or > 63 || _targets.AsSpan(0, index).Contains(_targets[index]))
            {
                throw new ArgumentException("Invalid or duplicate raster export target.");
            }
        }
    }

    internal int WordCount
    {
        get
        {
            return _targets.Length * 4;
        }
    }

    internal int[] OutputRegisters()
    {
        var result = new int[WordCount];
        for (var index = 0; index < result.Length; index++)
        {
            result[index] = NativeLaneDecoder.ExportBase + index;
        }
        return result;
    }

    internal void ValidateGraph(Gfx10BlockGraph graph, int vgprs)
    {
        // A straight-line stage is the admitted contract here. In particular, a path that
        // never exports, an export in a loop, or divergent EXEC is not silently accepted.
        if (graph.Blocks.Length != 1)
        {
            throw new NotSupportedException("Raster export control flow has not been proved.");
        }
        var seen = 0;
        var done = false;
        foreach (var instruction in graph.Instructions)
        {
            if (instruction.Encoding == Gfx10Encoding.Exp)
            {
                _ = Decode(instruction, vgprs);
                var index = FindTarget(instruction);
                var bit = 1 << index;
                if (done || (seen & bit) != 0)
                {
                    throw new NotSupportedException("Duplicate or post-DONE export.");
                }
                seen |= bit;
                done = (instruction.Word0 & (1u << 11)) != 0;
                if (done && seen != (1 << _targets.Length) - 1)
                {
                    throw new NotSupportedException("DONE before complete stage exports.");
                }
            }
            else if (done && (instruction.Encoding != Gfx10Encoding.Sopp || instruction.Opcode is not (0 or 1)))
            {
                throw new NotSupportedException("Executable instruction after raster DONE.");
            }
        }
        if (!done || seen != (1 << _targets.Length) - 1)
        {
            throw new NotSupportedException("Missing complete raster exports.");
        }
    }

    internal LaneInstruction Decode(Gfx10Instruction instruction, int vgprs)
    {
        // EXP, EN=1111, COMPR=0, VM=0; reserved bits must be zero. Packed color,
        // partial exports, and valid-mask semantics require further stage analysis.
        if (instruction.Encoding != Gfx10Encoding.Exp || instruction.Bytes != 8
            || instruction.Flow != Gfx10Flow.Next || (instruction.Word0 & 0xfffff40fu) != 0xf800000fu)
        {
            throw new NotSupportedException("Unsupported raster export encoding.");
        }
        var target = FindTarget(instruction);
        var operands = new LaneOperand[4];
        var writes = new int[4];
        for (var channel = 0; channel < 4; channel++)
        {
            var register = (int)((instruction.Word1 >> (channel * 8)) & 255u);
            if (register >= vgprs)
            {
                throw new InvalidDataException("Export source exceeds native register bank.");
            }
            operands[channel] = LaneOperand.Read(NativeLaneDecoder.VectorBase + register);
            writes[channel] = NativeLaneDecoder.ExportBase + target * 4 + channel;
        }
        return new LaneInstruction(LaneOperation.Export, 0, default, operands, writes);
    }

    private int FindTarget(Gfx10Instruction instruction)
    {
        var target = (int)((instruction.Word0 >> 4) & 63u);
        var index = Array.IndexOf(_targets, target);
        if (index < 0)
        {
            throw new NotSupportedException($"Unbound raster export target {target}.");
        }
        return index;
    }
}
