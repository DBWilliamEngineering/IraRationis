// /*
//  * @file RasterInstructionReader.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Shaders\Raster\NativeInstructions\RasterInstructionReader.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.Buffers.Binary;

namespace IraRationis.Shaders.Raster.NativeInstructions;

// Encoding fields follow AMD's RDNA2 ISA. This reader accepts only the named contract at its current offset.
internal ref struct RasterInstructionReader
{
    private readonly ReadOnlySpan<byte> _code;

    private int _offset;

    internal RasterInstructionReader(
        ReadOnlySpan<byte> code)
    {
        if (code.IsEmpty || (code.Length & 3) != 0 || code.Length > 4096)
        {
            throw new InvalidDataException(message: "Invalid raster native instruction extent.");
        }

        _code = code;
        _offset = 0;
    }

    internal static uint Vector(
        uint register)
    {
        return 256 + register;
    }

    internal void IdentityHeader()
    {
        for (var headerIndex = 0; headerIndex < 2; headerIndex++)
        {
            var instruction = Next();
            var operands = Next();

            if ((instruction & 0xffff0000) != 0xd5800000
                || ((operands >> 18) & 0x1ff) != 255
                || (operands & 0xf8000000) != 0)
            {
                throw new NotSupportedException(message: "Unsupported raster native identity header.");
            }

            _ = Next();
        }
    }

    internal void SwapProgramCounter(
        uint destination,
        uint source)
    {
        ScalarUnary(
            operation: 33,
            destination: destination,
            source: source);
    }

    internal void Move32(
        uint destination,
        uint source,
        uint? literal = null)
    {
        ScalarUnary(
            operation: 3,
            destination: destination,
            source: source,
            literal: literal);
    }

    internal void Move64(
        uint destination,
        uint source)
    {
        ScalarUnary(
            operation: 4,
            destination: destination,
            source: source);
    }

    internal void WholeQuadMask(
        uint destination,
        uint source)
    {
        ScalarUnary(
            operation: 10,
            destination: destination,
            source: source);
    }

    internal void And64(
        uint destination,
        uint left,
        uint right)
    {
        Require(
            expected: 0x80000000 | (15U << 23) | (destination << 16) | (right << 8) | left,
            operation: "S_AND_B64");
    }

    internal void MoveSmallInteger(
        uint destination,
        ushort value)
    {
        Require(
            expected: 0xb0000000 | (destination << 16) | value,
            operation: "S_MOVK_I32");
    }

    internal void CompareEqual(
        uint left,
        uint right)
    {
        Require(
            expected: 0xbf000000 | (6U << 16) | (right << 8) | left,
            operation: "S_CMP_EQ_U32");
    }

    internal void Prefetch(
        ushort distance)
    {
        ScalarControl(
            operation: 32,
            immediate: distance);
    }

    internal void Wait(
        ushort counters)
    {
        ScalarControl(
            operation: 12,
            immediate: counters);
    }

    internal void BranchIfEqual(
        ushort displacement)
    {
        ScalarControl(
            operation: 5,
            immediate: displacement);
    }

    internal void ScalarNoOperation()
    {
        ScalarControl(
            operation: 0,
            immediate: 0);
    }

    internal void End()
    {
        ScalarControl(
            operation: 1,
            immediate: 0);
    }

    internal void LoadDescriptor(
        uint destination,
        uint pointerBase,
        uint dwords,
        uint byteOffset)
    {
        var opcode = dwords switch
        {
            4 => 2U,
            8 => 3U,
            var _ => throw new InvalidOperationException(message: "Unsupported descriptor extent in raster contract.")
        };

        ScalarMemory(
            operation: opcode,
            destination: destination,
            sourceBase: pointerBase,
            byteOffset: byteOffset);
    }

    internal void LoadBuffer(
        uint destination,
        uint descriptorBase,
        uint dwords,
        uint byteOffset)
    {
        var opcode = dwords switch
        {
            1 => 8U,
            4 => 10U,
            8 => 11U,
            16 => 12U,
            var _ => throw new InvalidOperationException(message: "Unsupported buffer extent in raster contract.")
        };

        ScalarMemory(
            operation: opcode,
            destination: destination,
            sourceBase: descriptorBase,
            byteOffset: byteOffset);
    }

    internal void FusedMultiplyAdd(
        uint destination,
        uint left,
        uint right,
        uint addend,
        uint negations = 0)
    {
        Require(
            expected: 0xd4000000 | (331U << 16) | destination,
            operation: "V_FMA_F32");

        Require(
            expected: left | (right << 9) | (addend << 18) | (negations << 29),
            operation: "V_FMA_F32 operands");
    }

    internal void Accumulate(
        uint destination,
        uint left,
        uint rightVector)
    {
        VectorBinary(
            operation: 43,
            destination: destination,
            left: left,
            rightVector: rightVector);
    }

    internal void AccumulateNegatedProduct(
        uint destination,
        uint left,
        uint right)
    {
        Require(
            expected: 0xd4000000 | (299U << 16) | destination,
            operation: "V_FMAC_F32");

        Require(
            expected: left | (right << 9) | (1U << 29),
            operation: "V_FMAC_F32 operands");
    }

    internal void MultiplyLegacy(
        uint destination,
        uint left,
        uint rightVector)
    {
        VectorBinary(
            operation: 7,
            destination: destination,
            left: left,
            rightVector: rightVector);
    }

    internal void Add(
        uint destination,
        uint left,
        uint rightVector)
    {
        VectorBinary(
            operation: 3,
            destination: destination,
            left: left,
            rightVector: rightVector);
    }

    internal void Subtract(
        uint destination,
        uint left,
        uint rightVector)
    {
        VectorBinary(
            operation: 4,
            destination: destination,
            left: left,
            rightVector: rightVector);
    }

    internal void Maximum(
        uint destination,
        uint left,
        uint rightVector)
    {
        VectorBinary(
            operation: 16,
            destination: destination,
            left: left,
            rightVector: rightVector);
    }

    internal void PackHalfTowardZero(
        uint destination,
        uint left,
        uint rightVector)
    {
        VectorBinary(
            operation: 47,
            destination: destination,
            left: left,
            rightVector: rightVector);
    }

    internal void VectorNoOperation()
    {
        Require(
            expected: 0x7e000000,
            operation: "V_NOP");
    }

    internal void MoveVector32(
        uint destination,
        uint source)
    {
        VectorUnary(
            operation: 1,
            destination: destination,
            source: source,
            operationName: "V_MOV_B32");
    }

    internal void Exp2(
        uint destination,
        uint source)
    {
        VectorUnary(
            operation: 37,
            destination: destination,
            source: source,
            operationName: "V_EXP_F32");
    }

    internal void Log2(
        uint destination,
        uint source)
    {
        VectorUnary(
            operation: 39,
            destination: destination,
            source: source,
            operationName: "V_LOG_F32");
    }

    internal void Reciprocal(
        uint destination,
        uint source)
    {
        VectorUnary(
            operation: 42,
            destination: destination,
            source: source,
            operationName: "V_RCP_F32");
    }

    internal void Interpolate(
        uint destination,
        uint attribute,
        uint component,
        bool secondPhase)
    {
        Interpolate(
            destination: destination,
            attribute: attribute,
            component: component,
            phase: secondPhase
                ? 1U
                : 0U);
    }

    internal void InterpolateProvokingVertex(
        uint destination,
        uint attribute,
        uint component)
    {
        Interpolate(
            destination: destination,
            attribute: attribute,
            component: component,
            phase: 2U);
    }

    private void Interpolate(
        uint destination,
        uint attribute,
        uint component,
        uint phase)
    {
        Require(
            expected: 0xc8000000 | (destination << 18) | (phase << 16) | (attribute << 10) | (component << 8) | phase,
            operation: "V_INTERP_F32");
    }

    internal void SamplePlane(
        uint destination,
        uint resourceBase,
        uint samplerBase,
        uint firstCoordinate,
        uint secondCoordinate)
    {
        var separateAddress = secondCoordinate != firstCoordinate + 1;

        Require(
            expected: 0xf0000000
            | (32U << 18)
            | (1U << 8)
            | (1U << 3)
            | (separateAddress
                ? 2U
                : 0U),
            operation: "IMAGE_SAMPLE 2D red");

        Require(
            expected: firstCoordinate | (destination << 8) | ((resourceBase / 4) << 16) | ((samplerBase / 4) << 21),
            operation: "IMAGE_SAMPLE descriptors");

        if (separateAddress)
        {
            Require(
                expected: secondCoordinate,
                operation: "IMAGE_SAMPLE nonsequential address");
        }
    }

    internal void SampleLookup(
        uint destination,
        uint resourceBase,
        uint samplerBase,
        uint coordinateBase)
    {
        SampleLodZero(
            destination: destination,
            resourceBase: resourceBase,
            samplerBase: samplerBase,
            coordinateBase: coordinateBase,
            dimension: 2,
            channelMask: 7);
    }

    internal void SampleLodZeroAlpha(
        uint destination,
        uint resourceBase,
        uint samplerBase,
        uint coordinateBase)
    {
        SampleLodZero(
            destination: destination,
            resourceBase: resourceBase,
            samplerBase: samplerBase,
            coordinateBase: coordinateBase,
            dimension: 1,
            channelMask: 8);
    }

    private void SampleLodZero(
        uint destination,
        uint resourceBase,
        uint samplerBase,
        uint coordinateBase,
        uint dimension,
        uint channelMask)
    {
        Require(
            expected: 0xf0000000 | (39U << 18) | (channelMask << 8) | (dimension << 3),
            operation: "IMAGE_SAMPLE_LZ");

        Require(
            expected: coordinateBase | (destination << 8) | ((resourceBase / 4) << 16) | ((samplerBase / 4) << 21),
            operation: "IMAGE_SAMPLE_LZ descriptors");
    }

    internal void Export(
        uint target,
        uint first,
        uint second,
        uint third,
        uint fourth,
        bool done = false,
        bool compressed = false,
        bool validMask = false)
    {
        Require(
            expected: 0xf8000000
            | 15U
            | (target << 4)
            | (compressed
                ? 1U << 10
                : 0)
            | (done
                ? 1U << 11
                : 0)
            | (validMask
                ? 1U << 12
                : 0),
            operation: "EXP");

        Require(
            expected: first | (second << 8) | (third << 16) | (fourth << 24),
            operation: "EXP source registers");
    }

    internal void Padding()
    {
        for (; _offset < _code.Length;)
        {
            Require(
                expected: 0xbf9f0000,
                operation: "S_CODE_END padding");
        }
    }

    private void ScalarUnary(
        uint operation,
        uint destination,
        uint source,
        uint? literal = null)
    {
        Require(
            expected: 0xbe800000 | (destination << 16) | (operation << 8) | source,
            operation: "scalar unary operation");

        if (source == 255)
        {
            Require(
                expected: literal ?? throw new InvalidOperationException(message: "Missing scalar literal contract."),
                operation: "scalar literal");
        }
    }

    private void ScalarControl(
        uint operation,
        ushort immediate)
    {
        Require(
            expected: 0xbf800000 | (operation << 16) | immediate,
            operation: "scalar control operation");
    }

    private void ScalarMemory(
        uint operation,
        uint destination,
        uint sourceBase,
        uint byteOffset)
    {
        Require(
            expected: 0xf4000000 | (operation << 18) | (destination << 6) | (sourceBase / 2),
            operation: "scalar memory operation");

        Require(
            expected: 0xfa000000 | byteOffset,
            operation: "scalar memory byte offset / null scalar offset");
    }

    private void VectorBinary(
        uint operation,
        uint destination,
        uint left,
        uint rightVector)
    {
        Require(
            expected: (operation << 25) | (destination << 17) | (rightVector << 9) | left,
            operation: "vector binary operation");
    }

    private void VectorUnary(
        uint operation,
        uint destination,
        uint source,
        string operationName)
    {
        Require(
            expected: 0x7e000000 | (destination << 17) | (operation << 9) | source,
            operation: operationName);
    }

    private void Require(
        uint expected,
        string operation)
    {
        var offset = _offset;
        var actual = Next();

        if (actual != expected)
        {
            throw new NotSupportedException(
                message: $"Raster {operation} differs at native offset 0x{offset:X}: "
                + $"expected 0x{expected:X8}, received 0x{actual:X8}.");
        }
    }

    private uint Next()
    {
        if (_offset > _code.Length - 4)
        {
            throw new InvalidDataException(message: "Truncated raster native instruction.");
        }

        var value = BinaryPrimitives.ReadUInt32LittleEndian(source: _code[_offset..]);

        _offset += 4;

        return value;
    }

    internal static void VerifyAuthoredContracts()
    {
        var arithmetic = Convert.FromHexString(s: "07004BD501040E00");
        var reader = new RasterInstructionReader(code: arithmetic);

        reader.FusedMultiplyAdd(
            destination: 7,
            left: 1,
            right: Vector(register: 2),
            addend: 3);

        arithmetic[0] = 6;

        try
        {
            reader = new RasterInstructionReader(code: arithmetic);

            reader.FusedMultiplyAdd(
                destination: 7,
                left: 1,
                right: Vector(register: 2),
                addend: 3);

            throw new InvalidOperationException(message: "Planar native register mutation was accepted.");
        }
        catch (NotSupportedException)
        {
        }

        try
        {
            reader = new RasterInstructionReader(
                code: arithmetic.AsSpan(
                    start: 0,
                    length: 4));

            reader.FusedMultiplyAdd(
                destination: 6,
                left: 1,
                right: Vector(register: 2),
                addend: 3);

            throw new InvalidOperationException(message: "Planar truncated operand was accepted.");
        }
        catch (InvalidDataException)
        {
        }

        var header = new byte[24];

        for (var offset = 0; offset < header.Length; offset += 12)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(
                destination: header.AsSpan(start: offset),
                value: 0xd5800000);

            BinaryPrimitives.WriteUInt32LittleEndian(
                destination: header.AsSpan(start: offset + 4),
                value: 255U << 18);
        }

        reader = new RasterInstructionReader(code: header);
        reader.IdentityHeader();

        header[2] ^= 1;

        try
        {
            reader = new RasterInstructionReader(code: header);
            reader.IdentityHeader();

            throw new InvalidOperationException(message: "Planar non-NOP header was accepted.");
        }
        catch (NotSupportedException)
        {
        }
    }
}
