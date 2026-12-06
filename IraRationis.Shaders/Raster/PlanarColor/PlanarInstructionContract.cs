// /*
//  * @file PlanarInstructionContract.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Shaders\Raster\PlanarColor\PlanarInstructionContract.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using IraRationis.Shaders.Raster.NativeInstructions;

namespace IraRationis.Shaders.Raster.PlanarColor;

internal static class PlanarInstructionContract
{
    internal static void ValidateVertex(
        ReadOnlySpan<byte> code)
    {
        var reader = new RasterInstructionReader(code: code);

        reader.IdentityHeader();

        reader.SwapProgramCounter(
            destination: 4,
            source: 4);

        reader.Prefetch(distance: 3);

        reader.Move32(
            destination: 9,
            source: 128);

        reader.LoadDescriptor(
            destination: 32,
            pointerBase: 8,
            dwords: 4,
            byteOffset: 0);

        reader.LoadDescriptor(
            destination: 16,
            pointerBase: 8,
            dwords: 4,
            byteOffset: 0xc0);

        reader.LoadDescriptor(
            destination: 0,
            pointerBase: 8,
            dwords: 4,
            byteOffset: 0xa0);

        reader.Wait(counters: 0xc07f);

        reader.LoadBuffer(
            destination: 0,
            descriptorBase: 0,
            dwords: 16,
            byteOffset: 0x160);

        for (uint row = 0; row < 4; row++)
        {
            reader.LoadBuffer(
                destination: 20 + 4 * row,
                descriptorBase: 32,
                dwords: 4,
                byteOffset: row * 16);
        }

        reader.Wait(counters: 0x0070);

        for (uint component = 0; component < 3; component++)
        {
            reader.FusedMultiplyAdd(
                destination: component,
                left: 20 + component,
                right: RasterInstructionReader.Vector(register: 4),
                addend: 32 + component);
        }

        for (uint component = 0; component < 3; component++)
        {
            reader.Accumulate(
                destination: component,
                left: 24 + component,
                rightVector: 5);
        }

        for (uint component = 0; component < 3; component++)
        {
            reader.Accumulate(
                destination: component,
                left: 28 + component,
                rightVector: 6);
        }

        ReadOnlySpan<uint> clipRegisters = [3, 4, 7, 0];

        for (var component = 0; component < clipRegisters.Length; component++)
        {
            reader.MultiplyLegacy(
                destination: clipRegisters[index: component],
                left: (uint)component,
                rightVector: 0);
        }

        reader.LoadBuffer(
            destination: 0,
            descriptorBase: 16,
            dwords: 4,
            byteOffset: 0x60);

        for (uint row = 1; row <= 2; row++)
        {
            for (var component = 0; component < clipRegisters.Length; component++)
            {
                reader.Accumulate(
                    destination: clipRegisters[index: component],
                    left: 4 * row + (uint)component,
                    rightVector: row);
            }
        }

        reader.Add(
            destination: 3,
            left: 12,
            rightVector: 3);

        reader.Add(
            destination: 10,
            left: 13,
            rightVector: 4);

        reader.Add(
            destination: 5,
            left: 14,
            rightVector: 7);

        reader.Add(
            destination: 0,
            left: 15,
            rightVector: 0);

        reader.Export(
            target: 12,
            first: 3,
            second: 10,
            third: 5,
            fourth: 0,
            done: true);

        reader.Wait(counters: 0xc07f);

        reader.MultiplyLegacy(
            destination: 1,
            left: 0,
            rightVector: 8);

        reader.MultiplyLegacy(
            destination: 4,
            left: 1,
            rightVector: 9);

        reader.MultiplyLegacy(
            destination: 6,
            left: 2,
            rightVector: 8);

        reader.MultiplyLegacy(
            destination: 7,
            left: 3,
            rightVector: 9);

        reader.Export(
            target: 32,
            first: 12,
            second: 13,
            third: 14,
            fourth: 15);

        reader.Export(
            target: 33,
            first: 1,
            second: 4,
            third: 6,
            fourth: 7);

        reader.End();
        reader.Padding();
    }

    internal static void ValidatePixel(
        ReadOnlySpan<byte> code)
    {
        var reader = new RasterInstructionReader(code: code);

        reader.IdentityHeader();
        reader.Prefetch(distance: 3);

        reader.Move64(
            destination: 10,
            source: 126);

        reader.WholeQuadMask(
            destination: 126,
            source: 126);

        reader.Move32(
            destination: 2,
            source: 9);

        reader.Move32(
            destination: 9,
            source: 128);

        reader.Move32(
            destination: 124,
            source: 2);

        reader.LoadDescriptor(
            destination: 12,
            pointerBase: 8,
            dwords: 8,
            byteOffset: 0x60);

        reader.LoadDescriptor(
            destination: 20,
            pointerBase: 8,
            dwords: 8,
            byteOffset: 0x20);

        reader.LoadDescriptor(
            destination: 28,
            pointerBase: 8,
            dwords: 8,
            byteOffset: 0x40);

        reader.LoadDescriptor(
            destination: 4,
            pointerBase: 8,
            dwords: 4,
            byteOffset: 0xc0);

        ReadOnlySpan<uint> coordinateRegisters = [2, 3, 4, 7];

        for (var phase = 0; phase < 2; phase++)
        {
            for (var component = 0; component < coordinateRegisters.Length; component++)
            {
                reader.Interpolate(
                    destination: coordinateRegisters[index: component],
                    attribute: 1,
                    component: (uint)component,
                    secondPhase: phase != 0);
            }
        }

        reader.And64(
            destination: 126,
            left: 126,
            right: 10);

        reader.MoveSmallInteger(
            destination: 36,
            value: 0x0092);

        reader.Move32(
            destination: 37,
            source: 255,
            literal: 0x00c00000);

        reader.Move32(
            destination: 38,
            source: 255,
            literal: 0x14500000);

        reader.Move32(
            destination: 39,
            source: 128);

        reader.Interpolate(
            destination: 8,
            attribute: 0,
            component: 1,
            secondPhase: false);

        reader.Wait(counters: 0xc07f);

        reader.SamplePlane(
            destination: 2,
            resourceBase: 28,
            samplerBase: 36,
            firstCoordinate: 2,
            secondCoordinate: 3);

        reader.SamplePlane(
            destination: 3,
            resourceBase: 20,
            samplerBase: 36,
            firstCoordinate: 4,
            secondCoordinate: 7);

        reader.SamplePlane(
            destination: 4,
            resourceBase: 12,
            samplerBase: 36,
            firstCoordinate: 4,
            secondCoordinate: 7);

        reader.LoadBuffer(
            destination: 0,
            descriptorBase: 4,
            dwords: 1,
            byteOffset: 0x80);

        reader.VectorNoOperation();

        reader.LoadBuffer(
            destination: 12,
            descriptorBase: 4,
            dwords: 16,
            byteOffset: 0);

        reader.Interpolate(
            destination: 7,
            attribute: 0,
            component: 0,
            secondPhase: false);

        reader.Interpolate(
            destination: 11,
            attribute: 0,
            component: 2,
            secondPhase: false);

        reader.Interpolate(
            destination: 8,
            attribute: 0,
            component: 1,
            secondPhase: true);

        reader.Interpolate(
            destination: 7,
            attribute: 0,
            component: 0,
            secondPhase: true);

        reader.Interpolate(
            destination: 11,
            attribute: 0,
            component: 2,
            secondPhase: true);

        reader.Wait(counters: 0x0072);

        reader.Maximum(
            destination: 2,
            left: 0,
            rightVector: 2);

        reader.LoadBuffer(
            destination: 0,
            descriptorBase: 4,
            dwords: 1,
            byteOffset: 0x70);

        reader.MultiplyLegacy(
            destination: 5,
            left: 24,
            rightVector: 2);

        reader.MultiplyLegacy(
            destination: 6,
            left: 25,
            rightVector: 2);

        reader.MultiplyLegacy(
            destination: 2,
            left: 26,
            rightVector: 2);

        reader.Wait(counters: 0x3f71);

        reader.Accumulate(
            destination: 5,
            left: 12,
            rightVector: 3);

        reader.Accumulate(
            destination: 6,
            left: 13,
            rightVector: 3);

        reader.Accumulate(
            destination: 2,
            left: 14,
            rightVector: 3);

        reader.Wait(counters: 0x3f70);

        reader.Accumulate(
            destination: 5,
            left: 16,
            rightVector: 4);

        reader.Accumulate(
            destination: 6,
            left: 17,
            rightVector: 4);

        reader.Accumulate(
            destination: 2,
            left: 18,
            rightVector: 4);

        reader.Add(
            destination: 10,
            left: 20,
            rightVector: 5);

        reader.Add(
            destination: 3,
            left: 21,
            rightVector: 6);

        reader.Add(
            destination: 5,
            left: 22,
            rightVector: 2);

        reader.Wait(counters: 0xc07f);

        reader.CompareEqual(
            left: 0,
            right: 128);

        reader.MultiplyLegacy(
            destination: 2,
            left: RasterInstructionReader.Vector(register: 10),
            rightVector: 7);

        reader.MultiplyLegacy(
            destination: 3,
            left: RasterInstructionReader.Vector(register: 3),
            rightVector: 8);

        reader.MultiplyLegacy(
            destination: 4,
            left: RasterInstructionReader.Vector(register: 5),
            rightVector: 11);

        reader.BranchIfEqual(displacement: 5);

        reader.LoadDescriptor(
            destination: 4,
            pointerBase: 8,
            dwords: 8,
            byteOffset: 0x80);

        reader.Wait(counters: 0xc07f);

        reader.SampleLookup(
            destination: 2,
            resourceBase: 4,
            samplerBase: 36,
            coordinateBase: 2);

        reader.Move32(
            destination: 124,
            source: 2);

        reader.Interpolate(
            destination: 5,
            attribute: 0,
            component: 3,
            secondPhase: false);

        reader.Interpolate(
            destination: 5,
            attribute: 0,
            component: 3,
            secondPhase: true);

        reader.Wait(counters: 0x3f70);
        reader.ScalarNoOperation();
        reader.ScalarNoOperation();

        reader.PackHalfTowardZero(
            destination: 0,
            left: RasterInstructionReader.Vector(register: 2),
            rightVector: 3);

        reader.PackHalfTowardZero(
            destination: 1,
            left: RasterInstructionReader.Vector(register: 4),
            rightVector: 5);

        reader.Export(
            target: 0,
            first: 0,
            second: 1,
            third: 0,
            fourth: 0,
            done: true,
            compressed: true,
            validMask: true);

        reader.End();
        reader.Padding();
    }
}
