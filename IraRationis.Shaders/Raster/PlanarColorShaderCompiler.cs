// /*
//  * @file PlanarColorShaderCompiler.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Shaders\Raster\PlanarColorShaderCompiler.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using IraRationis.Shaders.Containers;
using IraRationis.Shaders.Native;
using IraRationis.Shaders.Native.Models;
using IraRationis.Shaders.Raster.Models;
using IraRationis.Shaders.Raster.NativeInstructions;
using IraRationis.Shaders.Raster.PlanarColor;

namespace IraRationis.Shaders.Raster;

public static class PlanarColorShaderCompiler
{
    public static PlanarColorShaderPair Translate(
        ReadOnlyMemory<byte> vertex,
        ReadOnlyMemory<byte> pixel,
        ReadOnlyMemory<byte> root)
    {
        var vertexContainer = ShaderContainer.Parse(memory: vertex);
        var pixelContainer = ShaderContainer.Parse(memory: pixel);

        PlanarShaderContract.ValidateSignatures(
            vertex: vertexContainer,
            pixel: pixelContainer);

        PlanarShaderContract.ValidateRoot(root: ShaderContainer.Parse(memory: root));

        var vertexProgram = ReadProgram(
            container: vertexContainer,
            stage: NativeShaderStage.Vertex,
            vectorRegisters: 16,
            scalarRegisters: 38);

        var pixelProgram = ReadProgram(
            container: pixelContainer,
            stage: NativeShaderStage.Pixel,
            vectorRegisters: 12,
            scalarRegisters: 42);

        PlanarNativeMetadata.Validate(
            vertex: vertexProgram,
            pixel: pixelProgram);

        PlanarShaderContract.ValidateResources(
            vertex: vertexProgram,
            pixel: pixelProgram);

        PlanarInstructionContract.ValidateVertex(code: vertexProgram.Code);
        PlanarInstructionContract.ValidatePixel(code: pixelProgram.Code);

        return new PlanarColorShaderPair(
            VertexSource: PlanarColorShaderSource.Vertex,
            PixelSource: PlanarColorShaderSource.Pixel);
    }

    public static void VerifyAuthoredContracts()
    {
        RasterInstructionReader.VerifyAuthoredContracts();
        PlanarShaderContract.VerifyAuthoredContracts();
        PlanarNativeMetadata.VerifyAuthoredContracts();
    }

    private static NativeProgram ReadProgram(
        ShaderContainer container,
        NativeShaderStage stage,
        uint vectorRegisters,
        uint scalarRegisters)
    {
        var programs = NativeProgramReader.Read(container: container);

        if (programs.Count != 1
            || programs[index: 0].Stage != stage
            || !programs[index: 0].Wave64
            || programs[index: 0].LocalBytes != 0
            || programs[index: 0].VectorRegisters != vectorRegisters
            || programs[index: 0].ScalarRegisters != scalarRegisters)
        {
            throw new NotSupportedException(message: $"Unsupported planar-color {stage} stage or register contract.");
        }

        return programs[index: 0];
    }
}
