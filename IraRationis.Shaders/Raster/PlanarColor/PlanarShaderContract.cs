// /*
//  * @file PlanarShaderContract.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Shaders\Raster\PlanarColor\PlanarShaderContract.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.Buffers.Binary;
using System.Text;
using IraRationis.Shaders.Containers;
using IraRationis.Shaders.Native;

namespace IraRationis.Shaders.Raster.PlanarColor;

internal static class PlanarShaderContract
{
    internal static void ValidateSignatures(
        ShaderContainer vertex,
        ShaderContainer pixel)
    {
        ValidateSignature(
            container: vertex,
            tag: "ISG1",
            expected:
            [
                ("POSITION", 0U, 0U, 7U, 7U),
                ("TEXCOORD", 0U, 1U, 3U, 3U),
                ("COLOR", 0U, 2U, 15U, 15U)
            ]);

        ValidateSignature(
            container: vertex,
            tag: "OSG1",
            expected:
            [
                ("SV_Position", 1U, 0U, 15U, 0U),
                ("COLOR", 0U, 1U, 15U, 0U),
                ("TEXCOORD", 0U, 2U, 15U, 0U)
            ]);

        ValidateSignature(
            container: pixel,
            tag: "ISG1",
            expected:
            [
                ("SV_Position", 1U, 0U, 15U, 0U),
                ("COLOR", 0U, 1U, 15U, 15U),
                ("TEXCOORD", 0U, 2U, 15U, 15U)
            ]);

        ValidateSignature(
            container: pixel,
            tag: "OSG1",
            expected: [("SV_Target", 64U, 0U, 15U, 0U)]);
    }

    internal static void ValidateRoot(
        ShaderContainer root)
    {
        var data = root.Part(fourCc: "RTS0")
                ?.Data
            ?? throw new NotSupportedException(message: "Planar-color root signature is missing.");

        RequireWords(
            actual: data.Span,
            expected: [2, 1, 24, 0, 68, 1, 0, 0, 36, 1, 44, 2, 1, 27, 1, 1, uint.MaxValue],
            contract: "root signature envelope");
    }

    internal static void ValidateResources(
        NativeProgram vertex,
        NativeProgram pixel)
    {
        ReadOnlySpan<uint> rootLayout =
        [
            4, 0x00, 0, 3, 0,
            3, 0x00, 1, 2, 8,
            3, 0x08, 1, 6, 8,
            3, 0x10, 1, 5, 8,
            3, 0x18, 1, 7, 8,
            3, 0x20, 1, 10, 8,
            3, 0x28, 1, 0, 8,
            3, 0x30, 1, 3, 8
        ];

        RequireWords(
            actual: vertex.RootLayout,
            expected: rootLayout,
            contract: "vertex root layout");

        RequireWords(
            actual: pixel.RootLayout,
            expected: rootLayout,
            contract: "pixel root layout");

        RequireWords(
            actual: vertex.UsedResources,
            expected:
            [
                0x300, 0x00, 2, 0x40, 0x804,
                0x302, 0x28, 0, 0x00, 0x804,
                0x302, 0x30, 3, 0x00, 0x804
            ],
            contract: "vertex resource usage");

        RequireWords(
            actual: pixel.UsedResources,
            expected:
            [
                0x401, 0x00, 3, 0x00, 0x004,
                0x300, 0x08, 6, 0x04, 0x808,
                0x300, 0x10, 5, 0x04, 0x808,
                0x300, 0x18, 7, 0x04, 0x808,
                0x300, 0x20, 10, 0x04, 0x808,
                0x302, 0x30, 3, 0x00, 0x804
            ],
            contract: "pixel resource usage");
    }

    private static void ValidateSignature(
        ShaderContainer container,
        string tag,
        ReadOnlySpan<(string Name, uint System, uint Register, uint Mask, uint UsedMask)> expected)
    {
        var data = (container.Part(fourCc: tag)
                ?? throw new NotSupportedException(message: $"Planar-color {tag} signature is missing."))
            .Data.Span;

        var tableEnd = 8 + 32 * expected.Length;

        if (data.Length < tableEnd
            || Word(
                data: data,
                offset: 0)
            != (uint)expected.Length
            || Word(
                data: data,
                offset: 4)
            != 8)
        {
            throw new NotSupportedException(message: $"Unsupported planar-color {tag} signature shape.");
        }

        for (var elementIndex = 0; elementIndex < expected.Length; elementIndex++)
        {
            var offset = 8 + 32 * elementIndex;
            var element = expected[index: elementIndex];

            var nameOffset = Word(
                data: data,
                offset: offset + 4);

            if (nameOffset < tableEnd || nameOffset >= data.Length)
            {
                throw new InvalidDataException(
                    message: $"Planar-color {tag} semantic name is outside its string region.");
            }

            var nameBytes = data[(int)nameOffset..];
            var terminator = nameBytes.IndexOf(value: (byte)0);

            if (terminator < 0
                || !nameBytes[..terminator]
                    .SequenceEqual(other: Encoding.ASCII.GetBytes(s: element.Name))
                || Word(
                    data: data,
                    offset: offset)
                != 0
                || Word(
                    data: data,
                    offset: offset + 8)
                != 0
                || Word(
                    data: data,
                    offset: offset + 12)
                != element.System
                || Word(
                    data: data,
                    offset: offset + 16)
                != 3
                || Word(
                    data: data,
                    offset: offset + 20)
                != element.Register
                || data[index: offset + 24] != element.Mask
                || data[index: offset + 25] != element.UsedMask
                || data[index: offset + 26] != 0
                || data[index: offset + 27] != 0
                || Word(
                    data: data,
                    offset: offset + 28)
                != 0)
            {
                throw new NotSupportedException(message: $"Unsupported planar-color {tag} semantic {elementIndex}.");
            }
        }
    }

    private static void RequireWords(
        ReadOnlySpan<byte> actual,
        ReadOnlySpan<uint> expected,
        string contract)
    {
        if (actual.Length != expected.Length * 4)
        {
            throw new NotSupportedException(message: $"Planar-color {contract} length differs.");
        }

        for (var index = 0; index < expected.Length; index++)
        {
            if (Word(
                    data: actual,
                    offset: 4 * index)
                != expected[index: index])
            {
                throw new NotSupportedException(message: $"Planar-color {contract} differs at word {index}.");
            }
        }
    }

    private static uint Word(
        ReadOnlySpan<byte> data,
        int offset)
    {
        return BinaryPrimitives.ReadUInt32LittleEndian(source: data[offset..]);
    }

    internal static void VerifyAuthoredContracts()
    {
        var rootBytes = new byte[68];
        ReadOnlySpan<uint> rootWords = [2, 1, 24, 0, 68, 1, 0, 0, 36, 1, 44, 2, 1, 27, 1, 1, uint.MaxValue];

        for (var index = 0; index < rootWords.Length; index++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(
                destination: rootBytes.AsSpan(start: index * 4),
                value: rootWords[index: index]);
        }

        var root = new ShaderContainer(
            Digest: new byte[16],
            Major: 1,
            Minor: 0,
            Parts:
            [
                new ShaderPart(
                    FourCc: "RTS0",
                    Offset: 0,
                    Data: rootBytes)
            ]);

        ValidateRoot(root: root);

        rootBytes[52] = 28;

        try
        {
            ValidateRoot(root: root);

            throw new InvalidOperationException(message: "Planar root-register mutation was accepted.");
        }
        catch (NotSupportedException)
        {
        }
    }
}
