// SPDX-License-Identifier: GPL-3.0-or-later

namespace IraRationis.Shaders.Native;

public enum Gfx10Flow : byte
{
    Next,
    Jump,
    Conditional,
    End,
    Indirect
}

/// <summary>Structural decode, not a claim that the opcode has implemented semantics.</summary>
public readonly record struct Gfx10Instruction(
    int Offset,
    int Bytes,
    Gfx10Encoding Encoding,
    int Opcode,
    uint Word0,
    uint Word1,
    Gfx10Flow Flow,
    int Target)
{
    public int Next
    {
        get
        {
            return checked(Offset + Bytes);
        }
    }
}
