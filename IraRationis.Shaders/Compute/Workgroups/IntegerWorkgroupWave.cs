/*
 * @file IntegerWorkgroupWave.cs
 * @description Executes scalar control, active vector lanes and synchronous memory for a GFX10 wave64.
 * @author Damon William
 * @date 2026-12-03
 */

using System.Numerics;
using IraRationis.Shaders.Native;
using static IraRationis.Shaders.Compute.Workgroups.IntegerWorkgroupOperation;

namespace IraRationis.Shaders.Compute.Workgroups;

internal ref struct IntegerWorkgroupWave
{
    public const int Lanes = 64;
    public const int Terminated = -1;
    public const int NullScalarRegister = 125;

    private const int MaximumInstructions = 2_000_000;
    private const int ScalarRegisters = 128;
    private const int VectorSelectorBase = 256;
    private const int VccRegister = 106;
    private const int ExecRegister = 126;
    private const int DescriptorTableRegister = 5;
    private const int RegisterMask = 0xFF;
    private const int SourceMask = 0x1FF;
    private const int ScalarSourceMask = 0x7F;
    private const int InlineZero = 128;
    private const int HighestInlinePositive = 192;
    private const int LowestInlineNegative = 208;
    private const int LiteralSelector = 255;
    private const int CompareExecBit = 0x10;
    private const int ShiftMask = 31;
    private const uint BufferOffsetMask = 0xFFF;
    private const uint BufferOffsetEnabled = 0x1000;
    private const uint BufferIndexEnabled = 0x2000;
    private const uint ScalarByteOffsetMask = 0x1FFFFF;
    private const uint LocalPairStride = 64;

    private readonly Span<uint> _scalars;
    private readonly Span<uint> _vectors;
    private int _programCounter;
    private int _executed;
    private bool _scalarCondition;

    public IntegerWorkgroupWave(Span<uint> registers, int laneOrigin)
    {
        registers.Clear();
        _scalars = registers[..ScalarRegisters];
        _vectors = registers[ScalarRegisters..];
        _scalars[DescriptorTableRegister] = IntegerWorkgroupMemory.DescriptorTable;
        WritePair(ExecRegister, ulong.MaxValue);

        for (var lane = 0; lane < Lanes; lane++)
        {
            _vectors[lane] = (uint)(laneOrigin + lane);
        }
    }

    public static int RequiredWords(int vectorRegisters)
    {
        return ScalarRegisters + vectorRegisters * Lanes;
    }

    public int Run(ReadOnlySpan<IntegerWorkgroupInstruction> instructions, scoped IntegerWorkgroupMemory memory)
    {
        for (;;)
        {
            if ((uint)_programCounter >= (uint)instructions.Length || ++_executed > MaximumInstructions)
            {
                throw new InvalidDataException("GFX10 integer wave escaped its instruction range or step budget.");
            }

            ref readonly var instruction = ref instructions[_programCounter];
            _programCounter++;

            switch (instruction.Operation)
            {
                case GroupBarrier:
                    return instruction.Native.Offset;

                case End:
                    return Terminated;

                case Ordering:
                    // All memory instructions finish synchronously. Prefetch and wait counts add no dependencies.
                    break;

                case Branch:
                case BranchScalarFalse when !_scalarCondition:
                case BranchScalarTrue when _scalarCondition:
                case BranchVectorZero when ReadPair(VccRegister) == 0:
                case BranchVectorNonzero when ReadPair(VccRegister) != 0:
                case BranchExecZero when ReadPair(ExecRegister) == 0:
                    _programCounter = instruction.Target;

                    break;

                case BranchScalarFalse or BranchScalarTrue or BranchVectorZero or BranchVectorNonzero or BranchExecZero:
                    break;

                default:
                    try
                    {
                        Execute(instruction, memory);
                    }
                    catch (InvalidDataException exception)
                    {
                        throw new InvalidDataException($"GFX10 at 0x{instruction.Native.Offset:X}: {exception.Message}",
                            exception);
                    }

                    break;
            }
        }
    }

    private void Execute(in IntegerWorkgroupInstruction instruction, scoped IntegerWorkgroupMemory memory)
    {
        switch (instruction.Native.Encoding)
        {
            case Gfx10Encoding.Sop1 or Gfx10Encoding.Sop2 or Gfx10Encoding.Sopc:
                ExecuteScalar(instruction);

                break;

            case Gfx10Encoding.Smem:
                ExecuteScalarMemory(instruction, memory);

                break;

            case Gfx10Encoding.Vop1 or Gfx10Encoding.Vop2 or Gfx10Encoding.Vop3 or Gfx10Encoding.Vopc:
                ExecuteVector(instruction);

                break;

            case Gfx10Encoding.Ds:
                ExecuteLocal(instruction, memory);

                break;

            case Gfx10Encoding.Mubuf:
                ExecuteBuffer(instruction, memory);

                break;

            default:
                throw new InvalidDataException("Uncompiled GFX10 workgroup operation.");
        }
    }

    private void ExecuteScalar(in IntegerWorkgroupInstruction instruction)
    {
        var word = instruction.Native.Word0;
        var destination = (int)(word >> 16) & ScalarSourceMask;
        var first = (int)word & RegisterMask;
        var second = (int)(word >> 8) & RegisterMask;
        var literal = instruction.Literal;

        switch (instruction.Operation)
        {
            case MoveScalar:
                WriteScalar(destination, ReadScalar(first, literal));

                return;

            case MoveScalarPair:
                WritePair(destination, ReadPair(first));

                return;

            case PopulationCount:
                var count = (uint)BitOperations.PopCount(ReadPair(first));
                WriteScalar(destination, count);
                _scalarCondition = count != 0;

                return;

            case SaveAndExec:
                var previousMask = ReadPair(ExecRegister);
                var newMask = previousMask & ReadPair(first);
                WritePair(destination, previousMask);
                WritePair(ExecRegister, newMask);
                _scalarCondition = newMask != 0;

                return;

            case AndScalarPair or OrScalarPair or XorScalarPair or AndNotScalarPair:
                var firstPair = ReadPair(first);
                var secondPair = ReadPair(second);
                var result = instruction.Operation switch
                {
                    AndScalarPair => firstPair & secondPair,
                    OrScalarPair => firstPair | secondPair,
                    XorScalarPair => firstPair ^ secondPair,
                    _ => firstPair & ~secondPair
                };
                WritePair(destination, result);
                _scalarCondition = result != 0;

                return;

            case AddSignedScalar:
                var sum = (long)(int)ReadScalar(first, literal) + (int)ReadScalar(second, literal);
                WriteScalar(destination, (uint)sum);
                _scalarCondition = sum is < int.MinValue or > int.MaxValue;

                return;

            case CompareScalarEqual:
                _scalarCondition = ReadScalar(first, literal) == ReadScalar(second, literal);

                return;
        }

        var left = ReadScalar(first, literal);
        var right = ReadScalar(second, literal);
        var value = instruction.Operation switch
        {
            AndScalar => left & right,
            ShiftScalarLeft => left << ((int)right & ShiftMask),
            _ => throw new InvalidDataException("Uncompiled GFX10 scalar operation.")
        };

        WriteScalar(destination, value);
        _scalarCondition = value != 0;
    }

    private void ExecuteScalarMemory(in IntegerWorkgroupInstruction instruction,
        scoped IntegerWorkgroupMemory memory)
    {
        var source = (int)(instruction.Native.Word0 & 0x3F) * 2;
        var destination = (int)(instruction.Native.Word0 >> 6) & ScalarSourceMask;
        var offset = instruction.Native.Word1 & ScalarByteOffsetMask;

        if (instruction.Operation == LoadTableDescriptor)
        {
            var descriptor = memory.ReadDescriptor(ReadPair(source), offset);
            _scalars.Slice(destination, 4).Clear();
            WriteScalar(destination, descriptor);

            return;
        }

        var count = instruction.Operation == LoadConstantQuad ? 4 : 1;
        var index = memory.ResolveBuffer(_scalars[source], offset, 0, false, count, false);

        for (var word = 0; word < count; word++)
        {
            WriteScalar(destination + word, memory.ReadBuffer(index + word));
        }
    }

    private void ExecuteVector(in IntegerWorkgroupInstruction instruction)
    {
        var native = instruction.Native;
        var wide = native.Encoding == Gfx10Encoding.Vop3;
        var destination = wide ? (int)native.Word0 & RegisterMask : (int)(native.Word0 >> 17) & RegisterMask;
        var first = (int)(wide ? native.Word1 : native.Word0) & SourceMask;
        var second = wide
            ? (int)(native.Word1 >> 9) & SourceMask
            : VectorSelectorBase + ((int)(native.Word0 >> 9) & RegisterMask);
        var third = (int)(native.Word1 >> 18) & SourceMask;
        var active = ReadPair(ExecRegister);

        switch (instruction.Operation)
        {
            case ReadFirstLane:
                var firstLane = active == 0 ? 0 : BitOperations.TrailingZeroCount(active);
                WriteScalar(destination, ReadOperand(first, firstLane, instruction.Literal));

                return;

            case ReadLane:
                var selectedLane = (int)ReadScalar(second, instruction.Literal) & (Lanes - 1);
                WriteScalar(destination, ReadOperand(first, selectedLane, instruction.Literal));

                return;

            case >= CompareSignedLess and <= CompareUnsignedGreaterOrEqual:
                var compareExec = native.Encoding == Gfx10Encoding.Vopc && (native.Opcode & CompareExecBit) != 0;
                var compareDestination = compareExec ? ExecRegister : wide ? destination : VccRegister;
                WritePair(compareDestination, Compare(instruction, active, first, second));

                return;
        }

        var literal = instruction.Literal;
        var selection = instruction.Operation == SelectVector ? ReadPair(wide ? third : VccRegister) : 0;

        for (var lanes = active; lanes != 0; lanes &= lanes - 1)
        {
            var lane = BitOperations.TrailingZeroCount(lanes);
            var left = ReadOperand(first, lane, literal);
            var right = native.Encoding == Gfx10Encoding.Vop1 ? 0 : ReadOperand(second, lane, literal);
            var value = instruction.Operation switch
            {
                MoveVector => left,
                NotVector => ~left,
                SelectVector => (selection & (1UL << lane)) == 0 ? left : right,
                MinimumVector => Math.Min(left, right),
                ShiftVectorArithmeticRight => (uint)((int)right >> ((int)left & ShiftMask)),
                ShiftVectorLeft => right << ((int)left & ShiftMask),
                AndVector => left & right,
                AddVector => left + right,
                SubtractVector => left - right,
                SubtractVectorReverse => right - left,
                AddThreeVectors => left + right + ReadOperand(third, lane, literal),
                OrThreeVectors => left | right | ReadOperand(third, lane, literal),
                CountLowerLanes => (uint)BitOperations.PopCount(left & LowerLanes(Math.Min(lane, 32))) + right,
                CountUpperLanes => (uint)BitOperations.PopCount(left & LowerLanes(Math.Max(lane - 32, 0))) + right,
                _ => throw new InvalidDataException("Uncompiled GFX10 vector operation.")
            };

            Vector(destination, lane) = value;
        }
    }

    private ulong Compare(in IntegerWorkgroupInstruction instruction, ulong active, int first, int second)
    {
        var result = 0UL;

        for (var lanes = active; lanes != 0; lanes &= lanes - 1)
        {
            var lane = BitOperations.TrailingZeroCount(lanes);
            var left = ReadOperand(first, lane, instruction.Literal);
            var right = ReadOperand(second, lane, instruction.Literal);
            var match = instruction.Operation switch
            {
                CompareSignedLess => (int)left < (int)right,
                CompareSignedGreater => (int)left > (int)right,
                CompareUnsignedLess => left < right,
                CompareEqual => left == right,
                CompareUnsignedGreater => left > right,
                CompareNotEqual => left != right,
                CompareUnsignedGreaterOrEqual => left >= right,
                _ => throw new InvalidDataException("Uncompiled GFX10 compare operation.")
            };

            if (match)
            {
                result |= 1UL << lane;
            }
        }

        return result;
    }

    private void ExecuteLocal(in IntegerWorkgroupInstruction instruction, scoped IntegerWorkgroupMemory memory)
    {
        var addressRegister = (int)instruction.Native.Word1 & RegisterMask;
        var firstData = (int)(instruction.Native.Word1 >> 8) & RegisterMask;
        var secondData = (int)(instruction.Native.Word1 >> 16) & RegisterMask;
        var destination = (int)(instruction.Native.Word1 >> 24);
        var offset = instruction.Native.Word0 & 0xFFFF;
        var pair = instruction.Operation is ReadLocalPair or ReadLocalStridedPair or WriteLocalPair
            or WriteLocalStridedPair;
        var stride = instruction.Operation is ReadLocalStridedPair or WriteLocalStridedPair ? LocalPairStride : 1;
        var firstOffset = pair ? (offset & RegisterMask) * stride * sizeof(uint) : offset;
        var secondOffset = (offset >> 8) * stride * sizeof(uint);

        for (var lanes = ReadPair(ExecRegister); lanes != 0; lanes &= lanes - 1)
        {
            var lane = BitOperations.TrailingZeroCount(lanes);
            var address = Vector(addressRegister, lane);
            var firstAddress = address + firstOffset;

            switch (instruction.Operation)
            {
                case ReadLocal:
                    Vector(destination, lane) = memory.ReadLocal(firstAddress);

                    break;

                case ReadLocalPair or ReadLocalStridedPair:
                    Vector(destination, lane) = memory.ReadLocal(firstAddress);
                    Vector(destination + 1, lane) = memory.ReadLocal(address + secondOffset);

                    break;

                case WriteLocal:
                    memory.WriteLocal(firstAddress, Vector(firstData, lane));

                    break;

                case WriteLocalPair or WriteLocalStridedPair:
                    memory.WriteLocal(firstAddress, Vector(firstData, lane));
                    memory.WriteLocal(address + secondOffset, Vector(secondData, lane));

                    break;

                case AddLocalReturn:
                    var addOriginal = memory.ReadLocal(firstAddress);
                    memory.WriteLocal(firstAddress, addOriginal + Vector(firstData, lane));
                    Vector(destination, lane) = addOriginal;

                    break;

                case CompareStoreLocalReturn:
                    var compareOriginal = memory.ReadLocal(firstAddress);

                    if (compareOriginal == Vector(firstData, lane))
                    {
                        memory.WriteLocal(firstAddress, Vector(secondData, lane));
                    }

                    Vector(destination, lane) = compareOriginal;

                    break;
            }
        }
    }

    private void ExecuteBuffer(in IntegerWorkgroupInstruction instruction, scoped IntegerWorkgroupMemory memory)
    {
        var firstWord = instruction.Native.Word0;
        var secondWord = instruction.Native.Word1;
        var addressRegister = (int)secondWord & RegisterMask;
        var dataRegister = (int)(secondWord >> 8) & RegisterMask;
        var descriptor = _scalars[(int)((secondWord >> 16) & 0x1F) * 4];
        var constantOffset = (ulong)ReadScalar((int)(secondWord >> 24), instruction.Literal) +
                             (firstWord & BufferOffsetMask);
        var indexed = (firstWord & BufferIndexEnabled) != 0;
        var offsetEnabled = (firstWord & BufferOffsetEnabled) != 0;
        var store = instruction.Operation != LoadBuffer;
        var count = instruction.Operation switch
        {
            StoreBufferPair => 2,
            StoreBufferTriple => 3,
            _ => 1
        };

        for (var lanes = ReadPair(ExecRegister); lanes != 0; lanes &= lanes - 1)
        {
            var lane = BitOperations.TrailingZeroCount(lanes);
            var index = indexed ? Vector(addressRegister, lane) : 0;
            var offset = offsetEnabled ? Vector(addressRegister + (indexed ? 1 : 0), lane) : 0;
            var start = memory.ResolveBuffer(descriptor, constantOffset + offset, index, indexed, count, store);

            if (store)
            {
                for (var word = 0; word < count; word++)
                {
                    memory.WriteBuffer(start + word, Vector(dataRegister + word, lane));
                }
            }
            else
            {
                Vector(dataRegister, lane) = memory.ReadBuffer(start);
            }
        }
    }

    private uint ReadOperand(int selector, int lane, uint literal)
    {
        return selector < VectorSelectorBase
            ? ReadScalar(selector, literal)
            : Vector(selector - VectorSelectorBase, lane);
    }

    private uint ReadScalar(int selector, uint literal)
    {
        return selector switch
        {
            NullScalarRegister => 0,
            < ScalarRegisters => _scalars[selector],
            <= HighestInlinePositive => (uint)(selector - InlineZero),
            <= LowestInlineNegative => (uint)(HighestInlinePositive - selector),
            LiteralSelector => literal,
            _ => throw new InvalidDataException($"Unsupported scalar selector {selector}.")
        };
    }

    private void WriteScalar(int register, uint value)
    {
        _scalars[register] = value;
    }

    private ulong ReadPair(int selector)
    {
        return selector < ScalarRegisters - 1
            ? _scalars[selector] | ((ulong)_scalars[selector + 1] << 32)
            : (ulong)(int)ReadScalar(selector, 0);
    }

    private void WritePair(int register, ulong value)
    {
        _scalars[register] = (uint)value;
        _scalars[register + 1] = (uint)(value >> 32);
    }

    private ref uint Vector(int register, int lane)
    {
        return ref _vectors[register * Lanes + lane];
    }

    private static uint LowerLanes(int count)
    {
        return count == 32 ? uint.MaxValue : (1U << count) - 1;
    }
}
