// /*
//  * @file IntegerWorkgroupWave.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Shaders\Compute\Workgroups\IntegerWorkgroupWave.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

/*
 * @file IntegerWorkgroupWave.cs
 * @description Executes scalar control, active vector lanes and synchronous memory for a GFX10 wave64.
 * @author Damon William
 * @date 2026-12-03
 */

using System.Numerics;
using IraRationis.Shaders.Native;
using IraRationis.Shaders.Native.Semantics;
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

    internal const int OrdinaryScalarRegisters = VccRegister;

    private const int EightWordScalarLoad = 0x03;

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

    private const uint LocalPairStride = 64;

    private readonly Span<uint> _scalars;

    private readonly Span<uint> _vectors;

    private int _programCounter;

    private int _executed;

    private bool _scalarCondition;

    public IntegerWorkgroupWave(
        Span<uint> registers,
        int laneOrigin)
    {
        registers.Clear();
        _scalars = registers[..ScalarRegisters];
        _vectors = registers[ScalarRegisters..];
        _scalars[index: DescriptorTableRegister] = IntegerWorkgroupMemory.DescriptorTable;

        WritePair(
            register: ExecRegister,
            value: ulong.MaxValue);

        for (var lane = 0; lane < Lanes; lane++)
        {
            _vectors[index: lane] = (uint)(laneOrigin + lane);
        }
    }

    internal IntegerWorkgroupWave(
        Span<uint> registers,
        WorkgroupWaveProgress progress)
    {
        _scalars = registers[..ScalarRegisters];
        _vectors = registers[ScalarRegisters..];
        _programCounter = progress.ProgramCounter;
        _executed = progress.Executed;
        _scalarCondition = progress.ScalarCondition;
    }

    internal WorkgroupWaveProgress Progress
    {
        get
        {
            return new WorkgroupWaveProgress(
                ProgramCounter: _programCounter,
                Executed: _executed,
                ScalarCondition: _scalarCondition);
        }
    }

    public static int RequiredWords(
        int vectorRegisters)
    {
        return ScalarRegisters + vectorRegisters * Lanes;
    }

    public int Run(
        ReadOnlySpan<IntegerWorkgroupInstruction> instructions,
        scoped IntegerWorkgroupMemory memory)
    {
        for (;;)
        {
            if ((uint)_programCounter >= (uint)instructions.Length || ++_executed > MaximumInstructions)
            {
                throw new InvalidDataException(
                    message: "GFX10 integer wave escaped its instruction range or step budget.");
            }

            ref readonly var instruction = ref instructions[index: _programCounter];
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

                case SetProgramCounter:

                    var pcPair = (int)instruction.Native.Word0 & RegisterMask;
                    var computedTarget = ReadPair(selector: pcPair);
                    var provenTarget = (ulong)instructions[index: instruction.Target].Native.Offset;

                    if (computedTarget != provenTarget)
                    {
                        throw new InvalidDataException(
                            message: "PC-relative arithmetic differs from its proven branch target.");
                    }

                    _programCounter = instruction.Target;

                    break;

                case Branch:
                case BranchScalarFalse when !_scalarCondition:
                case BranchScalarTrue when _scalarCondition:
                case BranchVectorZero when ReadPair(selector: VccRegister) == 0:
                case BranchVectorNonzero when ReadPair(selector: VccRegister) != 0:
                case BranchExecZero when ReadPair(selector: ExecRegister) == 0:
                case BranchExecNonzero when ReadPair(selector: ExecRegister) != 0:

                    _programCounter = instruction.Target;

                    break;

                case BranchScalarFalse
                    or BranchScalarTrue
                    or BranchVectorZero
                    or BranchVectorNonzero
                    or BranchExecZero
                    or BranchExecNonzero:

                    break;

                default:

                    try
                    {
                        Execute(
                            instruction: instruction,
                            memory: memory);
                    }
                    catch (InvalidDataException exception)
                    {
                        throw new InvalidDataException(
                            message: $"GFX10 at 0x{instruction.Native.Offset:X}: {exception.Message}",
                            innerException: exception);
                    }

                    break;
            }
        }
    }

    private void Execute(
        in IntegerWorkgroupInstruction instruction,
        scoped IntegerWorkgroupMemory memory)
    {
        switch (instruction.Native.Encoding)
        {
            case Gfx10Encoding.Sop1 or Gfx10Encoding.Sop2 or Gfx10Encoding.Sopc or Gfx10Encoding.Sopk:

                ExecuteScalar(instruction: instruction);

                break;

            case Gfx10Encoding.Smem:

                ExecuteScalarMemory(
                    instruction: instruction,
                    memory: memory);

                break;

            case Gfx10Encoding.Vop1 or Gfx10Encoding.Vop2 or Gfx10Encoding.Vop3 or Gfx10Encoding.Vopc:

                ExecuteVector(instruction: instruction);

                break;

            case Gfx10Encoding.Ds:

                ExecuteLocal(
                    instruction: instruction,
                    memory: memory);

                break;

            case Gfx10Encoding.Mubuf:

                ExecuteBuffer(
                    instruction: instruction,
                    memory: memory);

                break;

            case Gfx10Encoding.Mimg:

                ExecuteImage(
                    instruction: instruction,
                    memory: memory);

                break;

            default:

                throw new InvalidDataException(message: "Uncompiled GFX10 workgroup operation.");
        }
    }

    private void ExecuteScalar(
        in IntegerWorkgroupInstruction instruction)
    {
        var word = instruction.Native.Word0;
        var destination = (int)(word >> 16) & ScalarSourceMask;
        var first = (int)word & RegisterMask;
        var second = (int)(word >> 8) & RegisterMask;
        var literal = instruction.Literal;

        switch (instruction.Operation)
        {
            case ScalarExtended:

                ExecuteExtendedScalar(
                    instruction: instruction,
                    destination: destination,
                    first: first,
                    second: second);

                return;

            case MoveScalar:

                WriteScalar(
                    register: destination,
                    value: ReadScalar(
                        selector: first,
                        literal: literal));

                return;

            case MoveScalarPair:

                WritePair(
                    register: destination,
                    value: ReadPair(selector: first));

                return;

            case ReadProgramCounter:

                // Reference code addresses are offsets into the program. The following scalar
                // add/subtract chain still writes both halves and propagates carry through SCC.
                WritePair(
                    register: destination,
                    value: (ulong)instruction.Native.Next);

                return;

            case PopulationCount:

                var count = (uint)BitOperations.PopCount(value: ReadPair(selector: first));

                WriteScalar(
                    register: destination,
                    value: count);

                _scalarCondition = count != 0;

                return;

            case SaveAndExec:

                if (destination == ExecRegister)
                {
                    throw new InvalidDataException(message: "Aliased saveexec destination is not admitted.");
                }

                var previousMask = ReadPair(selector: ExecRegister);
                var newMask = previousMask & ReadPair(selector: first);

                WritePair(
                    register: destination,
                    value: previousMask);

                WritePair(
                    register: ExecRegister,
                    value: newMask);

                _scalarCondition = newMask != 0;

                return;

            case AndScalarPair or OrScalarPair or XorScalarPair or AndNotScalarPair:

                var firstPair = ReadPair(selector: first);
                var secondPair = ReadPair(selector: second);

                var result = instruction.Operation switch
                {
                    AndScalarPair => firstPair & secondPair,
                    OrScalarPair => firstPair | secondPair,
                    XorScalarPair => firstPair ^ secondPair,
                    var _ => firstPair & ~secondPair
                };

                WritePair(
                    register: destination,
                    value: result);

                _scalarCondition = result != 0;

                return;

            case AddSignedScalar:

                var sum = (long)(int)ReadScalar(
                        selector: first,
                        literal: literal)
                    + (int)ReadScalar(
                        selector: second,
                        literal: literal);

                WriteScalar(
                    register: destination,
                    value: (uint)sum);

                _scalarCondition = sum is < int.MinValue or > int.MaxValue;

                return;

            case CompareScalarEqual:

                _scalarCondition = ReadScalar(
                        selector: first,
                        literal: literal)
                    == ReadScalar(
                        selector: second,
                        literal: literal);

                return;
        }

        var left = ReadScalar(
            selector: first,
            literal: literal);

        var right = ReadScalar(
            selector: second,
            literal: literal);

        var value = instruction.Operation switch
        {
            AndScalar => left & right,
            ShiftScalarLeft => left << ((int)right & ShiftMask),
            var _ => throw new InvalidDataException(message: "Uncompiled GFX10 scalar operation.")
        };

        WriteScalar(
            register: destination,
            value: value);

        _scalarCondition = value != 0;
    }

    private void ExecuteScalarMemory(
        in IntegerWorkgroupInstruction instruction,
        scoped IntegerWorkgroupMemory memory)
    {
        var source = (int)(instruction.Native.Word0 & 0x3F) * 2;
        var destination = (int)(instruction.Native.Word0 >> 6) & ScalarSourceMask;
        var offsetRegister = (int)(instruction.Native.Word1 >> 25);

        var offset = WorkgroupMemoryForms.ScalarOffset(
            instruction: instruction.Native,
            register: offsetRegister == NullScalarRegister
                ? 0U
                : ReadScalar(
                    selector: offsetRegister,
                    literal: instruction.Literal));

        if (instruction.Operation == LoadTableDescriptor)
        {
            var imageDescriptor = instruction.Native.Opcode == EightWordScalarLoad;

            var words = imageDescriptor
                ? WorkgroupImageDecoder.ResourceWords
                : NativeWorkgroupImageTable.BufferDescriptorWords;

            if (destination + words > OrdinaryScalarRegisters)
            {
                throw new InvalidDataException(message: "Descriptor load exceeds ordinary SGPRs.");
            }

            var table = ReadPair(selector: source);

            var registers = _scalars.Slice(
                start: destination,
                length: words);

            if (imageDescriptor)
            {
                memory.LoadImageDescriptor(
                    table: table,
                    offset: offset,
                    destination: registers);
            }
            else
            {
                var descriptor = memory.ReadDescriptor(
                    table: table,
                    offset: offset);

                registers.Clear();

                WriteScalar(
                    register: destination,
                    value: descriptor);
            }

            return;
        }

        var count = 1 << (instruction.Native.Opcode - 8);

        if (destination + count > OrdinaryScalarRegisters
            || source + NativeWorkgroupImageTable.BufferDescriptorWords > OrdinaryScalarRegisters
            || (source & 3) != 0)
        {
            throw new InvalidDataException(
                message: "Scalar buffer load exceeds ordinary SGPRs or descriptor alignment.");
        }

        var key = memory.BufferKey(
            words: _scalars.Slice(
                start: source,
                length: NativeWorkgroupImageTable.BufferDescriptorWords));

        var index = memory.ResolveBuffer(
            descriptor: key,
            offset: offset,
            index: 0,
            indexed: false,
            count: count,
            write: false);

        for (var word = 0; word < count; word++)
        {
            WriteScalar(
                register: destination + word,
                value: memory.ReadBuffer(index: index + word));
        }
    }

    private void ExecuteVector(
        in IntegerWorkgroupInstruction instruction)
    {
        var native = instruction.Native;
        var wide = native.Encoding == Gfx10Encoding.Vop3;

        var destination = wide
            ? (int)native.Word0 & RegisterMask
            : (int)(native.Word0 >> 17) & RegisterMask;

        var first = (int)(wide
                ? native.Word1
                : native.Word0)
            & SourceMask;

        var second = wide
            ? (int)(native.Word1 >> 9) & SourceMask
            : VectorSelectorBase + ((int)(native.Word0 >> 9) & RegisterMask);

        var third = (int)(native.Word1 >> 18) & SourceMask;
        var active = ReadPair(selector: ExecRegister);

        if (instruction.Operation == DppAdd)
        {
            WorkgroupDpp.Add(
                instruction: native,
                active: active,
                vectors: _vectors);

            return;
        }

        switch (instruction.Operation)
        {
            case ReadFirstLane:

                var firstLane = active == 0
                    ? 0
                    : BitOperations.TrailingZeroCount(value: active);

                WriteScalar(
                    register: destination,
                    value: ReadOperand(
                        selector: first,
                        lane: firstLane,
                        literal: instruction.Literal));

                return;

            case ReadLane:

                var selectedLane = (int)ReadScalar(
                        selector: second,
                        literal: instruction.Literal)
                    & (Lanes - 1);

                WriteScalar(
                    register: destination,
                    value: ReadOperand(
                        selector: first,
                        lane: selectedLane,
                        literal: instruction.Literal));

                return;

            case WriteLane:

                var writeLane = (int)ReadScalar(
                        selector: second,
                        literal: instruction.Literal)
                    & (Lanes - 1);

                Vector(
                    register: destination,
                    lane: writeLane) = ReadScalar(
                    selector: first,
                    literal: instruction.Literal);

                return;

            case >= CompareSignedLess and <= CompareUnsignedGreaterOrEqual:

                var compareExec = native.Encoding == Gfx10Encoding.Vopc && (native.Opcode & CompareExecBit) != 0;

                var compareDestination = compareExec
                    ? ExecRegister
                    : wide
                        ? destination
                        : VccRegister;

                WritePair(
                    register: compareDestination,
                    value: Compare(
                        instruction: instruction,
                        active: active,
                        first: first,
                        second: second));

                return;
        }

        var literal = instruction.Literal;

        var selection = instruction.Operation == SelectVector
            ? ReadPair(
                selector: wide
                    ? third
                    : VccRegister)
            : 0;

        for (var lanes = active; lanes != 0; lanes &= lanes - 1)
        {
            var lane = BitOperations.TrailingZeroCount(value: lanes);

            var left = ReadOperand(
                selector: first,
                lane: lane,
                literal: literal);

            var right = native.Encoding == Gfx10Encoding.Vop1
                ? 0
                : ReadOperand(
                    selector: second,
                    lane: lane,
                    literal: literal);

            var value = instruction.Operation switch
            {
                MoveVector => left,
                NotVector => ~left,
                SelectVector => (selection & (1UL << lane)) == 0
                    ? left
                    : right,
                MinimumVector => Math.Min(
                    val1: left,
                    val2: right),
                ShiftVectorArithmeticRight => (uint)((int)right >> ((int)left & ShiftMask)),
                ShiftVectorLeft => right << ((int)left & ShiftMask),
                AndVector => left & right,
                VectorExtended => VectorIntegerInstruction.Evaluate(
                    operation: instruction.VectorOperation,
                    a: left,
                    b: right,
                    c: instruction.VectorArity == IntegerVectorOperationInfo.TernaryArity
                        ? ReadOperand(
                            selector: third,
                            lane: lane,
                            literal: literal)
                        : IntegerWord32.Zero),
                VectorFloat when native.Encoding == Gfx10Encoding.Vop1 =>
                    WorkgroupFloatAlu.EvaluateApproximation(
                        opcode: native.Opcode,
                        operandBits: left),
                VectorFloat => WorkgroupFloatAlu.Evaluate(
                    opcode: native.Opcode,
                    leftBits: left,
                    rightBits: right,
                    accumulatorBits: Vector(
                        register: destination,
                        lane: lane)),
                AddVector => left + right,
                SubtractVector => left - right,
                SubtractVectorReverse => right - left,
                AddThreeVectors => left
                    + right
                    + ReadOperand(
                        selector: third,
                        lane: lane,
                        literal: literal),
                OrThreeVectors => left
                    | right
                    | ReadOperand(
                        selector: third,
                        lane: lane,
                        literal: literal),
                CountLowerLanes => WaveBitCountOperations.Evaluate(
                    operation: WaveBitCountOperation.LowerLaneCountAdd,
                    mask: left,
                    addend: right,
                    lane: lane),
                CountUpperLanes => WaveBitCountOperations.Evaluate(
                    operation: WaveBitCountOperation.UpperLaneCountAdd,
                    mask: left,
                    addend: right,
                    lane: lane),
                var _ => throw new InvalidDataException(message: "Uncompiled GFX10 vector operation.")
            };

            Vector(
                register: destination,
                lane: lane) = value;
        }
    }

    private ulong Compare(
        in IntegerWorkgroupInstruction instruction,
        ulong active,
        int first,
        int second)
    {
        var result = 0UL;

        for (var lanes = active; lanes != 0; lanes &= lanes - 1)
        {
            var lane = BitOperations.TrailingZeroCount(value: lanes);

            var left = ReadOperand(
                selector: first,
                lane: lane,
                literal: instruction.Literal);

            var right = ReadOperand(
                selector: second,
                lane: lane,
                literal: instruction.Literal);

            var match = instruction.Operation switch
            {
                CompareSignedLess => (int)left < (int)right,
                CompareSignedGreater => (int)left > (int)right,
                CompareUnsignedLess => left < right,
                CompareEqual => left == right,
                CompareUnsignedGreater => left > right,
                CompareNotEqual => left != right,
                CompareUnsignedGreaterOrEqual => left >= right,
                var _ => throw new InvalidDataException(message: "Uncompiled GFX10 compare operation.")
            };

            if (match)
            {
                result |= 1UL << lane;
            }
        }

        return result;
    }

    private void ExecuteLocal(
        in IntegerWorkgroupInstruction instruction,
        scoped IntegerWorkgroupMemory memory)
    {
        var addressRegister = (int)instruction.Native.Word1 & RegisterMask;
        var firstData = (int)(instruction.Native.Word1 >> 8) & RegisterMask;
        var secondData = (int)(instruction.Native.Word1 >> 16) & RegisterMask;
        var destination = (int)(instruction.Native.Word1 >> 24);
        var offset = instruction.Native.Word0 & 0xFFFF;

        var pair = instruction.Operation is ReadLocalPair
            or ReadLocalStridedPair
            or WriteLocalPair
            or WriteLocalStridedPair;

        var stride = instruction.Operation is ReadLocalStridedPair or WriteLocalStridedPair
            ? LocalPairStride
            : 1;

        var firstOffset = pair
            ? (offset & RegisterMask) * stride * sizeof(uint)
            : offset;

        var secondOffset = (offset >> 8) * stride * sizeof(uint);

        for (var lanes = ReadPair(selector: ExecRegister); lanes != 0; lanes &= lanes - 1)
        {
            var lane = BitOperations.TrailingZeroCount(value: lanes);

            var address = Vector(
                register: addressRegister,
                lane: lane);

            var firstAddress = address + firstOffset;

            switch (instruction.Operation)
            {
                case ReadLocal:

                    Vector(
                        register: destination,
                        lane: lane) = memory.ReadLocal(address: firstAddress);

                    break;

                case ReadLocalPair or ReadLocalStridedPair:

                    Vector(
                        register: destination,
                        lane: lane) = memory.ReadLocal(address: firstAddress);

                    Vector(
                        register: destination + 1,
                        lane: lane) = memory.ReadLocal(address: address + secondOffset);

                    break;

                case WriteLocal:

                    memory.WriteLocal(
                        address: firstAddress,
                        value: Vector(
                            register: firstData,
                            lane: lane));

                    break;

                case WriteLocalPair or WriteLocalStridedPair:

                    memory.WriteLocal(
                        address: firstAddress,
                        value: Vector(
                            register: firstData,
                            lane: lane));

                    memory.WriteLocal(
                        address: address + secondOffset,
                        value: Vector(
                            register: secondData,
                            lane: lane));

                    break;

                case AddLocalReturn:

                    var addOriginal = memory.ReadLocal(address: firstAddress);

                    memory.WriteLocal(
                        address: firstAddress,
                        value: addOriginal
                        + Vector(
                            register: firstData,
                            lane: lane));

                    Vector(
                        register: destination,
                        lane: lane) = addOriginal;

                    break;

                case CompareStoreLocalReturn:

                    var compareOriginal = memory.ReadLocal(address: firstAddress);

                    if (compareOriginal
                        == Vector(
                            register: firstData,
                            lane: lane))
                    {
                        memory.WriteLocal(
                            address: firstAddress,
                            value: Vector(
                                register: secondData,
                                lane: lane));
                    }

                    Vector(
                        register: destination,
                        lane: lane) = compareOriginal;

                    break;
            }
        }
    }

    private void ExecuteBuffer(
        in IntegerWorkgroupInstruction instruction,
        scoped IntegerWorkgroupMemory memory)
    {
        var firstWord = instruction.Native.Word0;
        var secondWord = instruction.Native.Word1;
        var addressRegister = (int)secondWord & RegisterMask;
        var dataRegister = (int)(secondWord >> 8) & RegisterMask;
        var resourceRegister = (int)((secondWord >> 16) & 0x1F) * 4;

        if (resourceRegister + NativeWorkgroupImageTable.BufferDescriptorWords > OrdinaryScalarRegisters)
        {
            throw new InvalidDataException(message: "Vector buffer descriptor exceeds ordinary SGPRs.");
        }

        var descriptor = memory.BufferKey(
            words: _scalars.Slice(
                start: resourceRegister,
                length: NativeWorkgroupImageTable.BufferDescriptorWords));

        var constantOffset = (ulong)ReadScalar(
                selector: (int)(secondWord >> 24),
                literal: instruction.Literal)
            + (firstWord & BufferOffsetMask);

        var indexed = (firstWord & BufferIndexEnabled) != 0;
        var offsetEnabled = (firstWord & BufferOffsetEnabled) != 0;
        var store = instruction.Operation != LoadBuffer;
        var atomic = instruction.Operation == AtomicBuffer;

        var count = atomic
            ? 1
            : WorkgroupMemoryForms.VectorWords(opcode: instruction.Native.Opcode);

        if (dataRegister + count > _vectors.Length / Lanes)
        {
            throw new InvalidDataException(message: "Buffer operation exceeds VGPR extent.");
        }

        for (var lanes = ReadPair(selector: ExecRegister); lanes != 0; lanes &= lanes - 1)
        {
            var lane = BitOperations.TrailingZeroCount(value: lanes);

            var index = indexed
                ? Vector(
                    register: addressRegister,
                    lane: lane)
                : 0;

            var offset = offsetEnabled
                ? Vector(
                    register: addressRegister
                    + (indexed
                        ? 1
                        : 0),
                    lane: lane)
                : 0;

            var start = memory.ResolveBuffer(
                descriptor: descriptor,
                offset: constantOffset + offset,
                index: index,
                indexed: indexed,
                count: count,
                write: store);

            if (atomic)
            {
                var original = memory.ReadBuffer(index: start);

                var value = WorkgroupMemoryForms.Atomic(
                    opcode: instruction.Native.Opcode,
                    previous: original,
                    operand: Vector(
                        register: dataRegister,
                        lane: lane));

                memory.WriteBuffer(
                    index: start,
                    value: value);

                if ((firstWord & 0x4000U) != 0)
                {
                    Vector(
                        register: dataRegister,
                        lane: lane) = original;
                }
            }
            else if (store)
            {
                for (var word = 0; word < count; word++)
                {
                    memory.WriteBuffer(
                        index: start + word,
                        value: Vector(
                            register: dataRegister + word,
                            lane: lane));
                }
            }
            else
            {
                for (var word = 0; word < count; word++)
                {
                    Vector(
                        register: dataRegister + word,
                        lane: lane) = memory.ReadBuffer(index: start + word);
                }
            }
        }
    }

    private void ExecuteImage(
        in IntegerWorkgroupInstruction instruction,
        scoped IntegerWorkgroupMemory memory)
    {
        var lanes = ReadPair(selector: ExecRegister);

        if (lanes == 0)
        {
            return;
        }

        var native = instruction.Native;

        if (!WorkgroupImageDecoder.TryDecode(
                instruction: native,
                addressWord: WorkgroupImageDecoder.AddressExtension(
                    instruction: native,
                    finalWord: instruction.Literal),
                vectorRegisters: _vectors.Length / Lanes,
                access: out var access))
        {
            throw new InvalidDataException(message: "Uncompiled GFX10 image operands.");
        }

        var image = memory.ResolveImage(
            descriptor: _scalars.Slice(
                start: access.ResourceRegister,
                length: WorkgroupImageDecoder.ResourceWords));

        for (; lanes != 0; lanes &= lanes - 1)
        {
            var lane = BitOperations.TrailingZeroCount(value: lanes);

            var mip = Vector(
                register: access.LodRegister,
                lane: lane);

            if (access.IsQuery)
            {
                (var width, var height) = image.Dimensions(mip: mip);

                Vector(
                    register: access.DestinationRegister,
                    lane: lane) = width;

                Vector(
                    register: access.DestinationRegister + 1,
                    lane: lane) = height;
            }
            else
            {
                var x = Vector(
                    register: access.XRegister,
                    lane: lane);

                var y = Vector(
                    register: access.YRegister,
                    lane: lane);

                Vector(
                    register: access.DestinationRegister,
                    lane: lane) = image.Load(
                    x: x,
                    y: y,
                    mip: mip);
            }
        }
    }

    private void ExecuteExtendedScalar(
        in IntegerWorkgroupInstruction instruction,
        int destination,
        int first,
        int second)
    {
        var native = instruction.Native;
        var literal = instruction.Literal;
        var opcode = native.Opcode;

        if (native.Encoding == Gfx10Encoding.Sopk)
        {
            var immediate = unchecked((uint)(short)native.Word0);

            if (opcode == 0)
            {
                WriteScalar(
                    register: destination,
                    value: immediate);
            }
            else if (opcode == 2)
            {
                if (_scalarCondition)
                {
                    WriteScalar(
                        register: destination,
                        value: immediate);
                }
            }
            else if (opcode is >= 3 and <= 14)
            {
                _scalarCondition = WorkgroupIntegerAlu.Compare(
                    opcode: opcode - 3,
                    left: ReadScalar(
                        selector: destination,
                        literal: literal),
                    right: opcode < 9
                        ? immediate
                        : (ushort)native.Word0);
            }
            else if (opcode == 15)
            {
                var sum = (long)(int)ReadScalar(
                        selector: destination,
                        literal: literal)
                    + (int)immediate;

                WriteScalar(
                    register: destination,
                    value: unchecked((uint)sum));

                _scalarCondition = sum is < int.MinValue or > int.MaxValue;
            }
            else
            {
                WriteScalar(
                    register: destination,
                    value: unchecked(ReadScalar(
                            selector: destination,
                            literal: literal)
                        * immediate));
            }

            return;
        }

        if (ScalarMaskInstruction.IsOpcode(instruction: native))
        {
            if (!ScalarMaskInstruction.TryDecode(
                    native: native,
                    result: out var mask))
            {
                throw new InvalidDataException(message: "Unsupported whole-quad mask operands or wave width.");
            }

            var operand = mask.IsPair
                ? ReadPair(selector: first)
                : ReadScalar(
                    selector: first,
                    literal: literal);

            var expanded = mask.Evaluate(operand: operand);

            if (mask.IsPair)
            {
                WritePair(
                    register: destination,
                    value: expanded);
            }
            else
            {
                WriteScalar(
                    register: destination,
                    value: (uint)expanded);
            }

            _scalarCondition = expanded != 0;

            return;
        }

        if (native.Encoding == Gfx10Encoding.Sop1)
        {
            if (opcode is 5 or 6)
            {
                if (_scalarCondition)
                {
                    if (opcode == 5)
                    {
                        WriteScalar(
                            register: destination,
                            value: ReadScalar(
                                selector: first,
                                literal: literal));
                    }
                    else
                    {
                        WritePair(
                            register: destination,
                            value: ReadPair(selector: first));
                    }
                }

                return;
            }

            if (opcode == 7)
            {
                var complement = ~ReadScalar(
                    selector: first,
                    literal: literal);

                WriteScalar(
                    register: destination,
                    value: complement);

                _scalarCondition = complement != 0;

                return;
            }

            if (opcode == 8)
            {
                var complement = ~ReadPair(selector: first);

                WritePair(
                    register: destination,
                    value: complement);

                _scalarCondition = complement != 0;

                return;
            }

            if (opcode == 0xb)
            {
                WriteScalar(
                    register: destination,
                    value: WorkgroupIntegerAlu.ReverseBits(
                        value: ReadScalar(
                            selector: first,
                            literal: literal)));

                return;
            }

            var previous = ReadPair(selector: ExecRegister);
            var operand = ReadPair(selector: first);

            var result = opcode switch
            {
                0x25 => previous | operand,
                0x26 => previous ^ operand,
                0x27 => previous & ~operand,
                var _ => throw new InvalidDataException(message: "Unsupported EXEC operation.")
            };

            if (destination == ExecRegister)
            {
                throw new InvalidDataException(message: "Aliased saveexec destination is not admitted.");
            }

            WritePair(
                register: destination,
                value: previous);

            WritePair(
                register: ExecRegister,
                value: result);

            _scalarCondition = result != 0;

            return;
        }

        if (native.Encoding == Gfx10Encoding.Sopc)
        {
            _scalarCondition = WorkgroupIntegerAlu.Compare(
                opcode: opcode,
                left: ReadScalar(
                    selector: first,
                    literal: literal),
                right: ReadScalar(
                    selector: second,
                    literal: literal));

            return;
        }

        if (opcode == 0xb)
        {
            var result = _scalarCondition
                ? ReadPair(selector: first)
                : ReadPair(selector: second);

            WritePair(
                register: destination,
                value: result);

            return;
        }

        if (opcode is ScalarPairShift.Left or ScalarPairShift.LogicalRight or ScalarPairShift.ArithmeticRight)
        {
            var shifted = ScalarPairShift.Apply(
                opcode: opcode,
                value: ReadPair(selector: first),
                count: ReadScalar(
                    selector: second,
                    literal: literal));

            WritePair(
                register: destination,
                value: shifted);

            _scalarCondition = shifted != 0;

            return;
        }

        if (opcode is 0x17 or 0x19 or 0x1b or 0x1d)
        {
            var leftPair = ReadPair(selector: first);
            var rightPair = ReadPair(selector: second);

            var result = opcode switch
            {
                0x17 => leftPair | ~rightPair,
                0x19 => ~(leftPair & rightPair),
                0x1b => ~(leftPair | rightPair),
                var _ => ~(leftPair ^ rightPair)
            };

            WritePair(
                register: destination,
                value: result);

            _scalarCondition = result != 0;

            return;
        }

        var value = WorkgroupIntegerAlu.Scalar(
            opcode: opcode,
            left: ReadScalar(
                selector: first,
                literal: literal),
            right: ReadScalar(
                selector: second,
                literal: literal),
            scc: ref _scalarCondition);

        WriteScalar(
            register: destination,
            value: value);
    }

    private uint ReadOperand(
        int selector,
        int lane,
        uint literal)
    {
        return selector < VectorSelectorBase
            ? ReadScalar(
                selector: selector,
                literal: literal)
            : Vector(
                register: selector - VectorSelectorBase,
                lane: lane);
    }

    private uint ReadScalar(
        int selector,
        uint literal)
    {
        return selector switch
        {
            NullScalarRegister => 0,
            >= 0 and < OrdinaryScalarRegisters or 106 or 107 or 124 or 126 or 127 => _scalars[index: selector],
            >= InlineZero and <= HighestInlinePositive => (uint)(selector - InlineZero),
            > HighestInlinePositive and <= LowestInlineNegative => unchecked((uint)(HighestInlinePositive - selector)),
            240 => 0x3F000000U, 241 => 0xBF000000U, 242 => 0x3F800000U, 243 => 0xBF800000U,
            244 => 0x40000000U, 245 => 0xC0000000U, 246 => 0x40800000U, 247 => 0xC0800000U,
            251 => ReadPair(selector: VccRegister) == 0
                ? 1U
                : 0U,
            252 => ReadPair(selector: ExecRegister) == 0
                ? 1U
                : 0U,
            253 => _scalarCondition
                ? 1U
                : 0U,
            LiteralSelector => literal,
            var _ => throw new InvalidDataException(message: $"Unsupported scalar selector {selector}.")
        };
    }

    private void WriteScalar(
        int register,
        uint value)
    {
        if (register == NullScalarRegister)
        {
            return;
        }

        if (register is not (>= 0 and < OrdinaryScalarRegisters or 106 or 107 or 124 or 126 or 127))
        {
            throw new InvalidDataException(message: $"Unsupported scalar destination {register}.");
        }

        _scalars[index: register] = value;
    }

    private static bool IsPairRegister(
        int register)
    {
        return (register is >= 0 and < OrdinaryScalarRegisters - 1 && (register & 1) == 0)
            || register is VccRegister or ExecRegister;
    }

    private ulong ReadPair(
        int selector)
    {
        if (IsPairRegister(register: selector))
        {
            return _scalars[index: selector] | ((ulong)_scalars[index: selector + 1] << 32);
        }

        if (selector is >= InlineZero and <= LowestInlineNegative or NullScalarRegister)
        {
            return unchecked((ulong)(int)ReadScalar(
                selector: selector,
                literal: 0));
        }

        throw new InvalidDataException(message: $"Unsupported scalar pair selector {selector}.");
    }

    private void WritePair(
        int register,
        ulong value)
    {
        if (!IsPairRegister(register: register))
        {
            throw new InvalidDataException(message: $"Unsupported scalar pair destination {register}.");
        }

        _scalars[index: register] = unchecked((uint)value);
        _scalars[index: register + 1] = (uint)(value >> 32);
    }

    private ref uint Vector(
        int register,
        int lane)
    {
        if ((uint)register >= (uint)(_vectors.Length / Lanes) || (uint)lane >= Lanes)
        {
            throw new InvalidDataException(message: "Vector operand exceeds the declared register image.");
        }

        return ref _vectors[index: register * Lanes + lane];
    }

    private static uint LowerLanes(
        int count)
    {
        return count == 32
            ? uint.MaxValue
            : (1U << count) - 1;
    }
}
