// /*
//  * @file ShaderCorpusEvidence.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Cli\Diagnostics\ShaderCorpusEvidence.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

/*
 * @file ShaderCorpusEvidence.cs
 * @description Reports shader signatures, native descriptor contracts, and target-sensitive opcodes.
 * @author Damon William
 * @date 2026-12-02
 */

using System.Buffers.Binary;
using System.Text;
using IraRationis.Shaders.Containers;
using IraRationis.Shaders.Native;
using IraRationis.Shaders.Native.Models;

namespace IraRationis.Cli.Diagnostics;

internal static class ShaderCorpusEvidence
{
    private const int SignatureHeaderBytes = 8;

    private const int SignatureElementBytes = 32;

    private const int MaximumSignatureElements = 128;

    private const int EncodingValueCount = byte.MaxValue + 1;

    private const int TargetSensitiveMultiplyAdd = 0x141;

    private const int RayIntersection32 = 0xe6;

    private const int RayIntersection64 = 0xe7;

    private static readonly Gfx10Encoding[] Encodings = Enum.GetValues<Gfx10Encoding>();

    internal static void WriteRequirementsHeader(
        TextWriter writer)
    {
        writer.Write(
            value:
            "containerSha256\tprogramIndex\tstage\tbindingLayout\tboundaryStatus\trayIntersections\ttargetSensitiveOpcode");

        foreach (var encoding in Encodings)
        {
            writer.Write(value: '\t');
            writer.Write(value: encoding.ToString());
        }

        writer.WriteLine();
    }

    internal static void WriteSignatures(
        TextWriter writer,
        string hash,
        ShaderContainer shader)
    {
        foreach (var part in shader.Parts)
        {
            if (part.FourCc is not ("ISG1" or "OSG1" or "PSG1" or "ISGN" or "OSGN" or "PCSG"))
            {
                continue;
            }

            var bytes = part.Data.Span;

            var shape = part.FourCc is "ISG1" or "OSG1" or "PSG1"
                ? FormatSignature(bytes: bytes)
                : "opaque";

            writer.WriteLine(value: $"{hash}\t{part.FourCc}\t{bytes.Length}\t{shape}");
        }
    }

    internal static void WriteProgram(
        TextWriter bindings,
        TextWriter requirements,
        string hash,
        int index,
        NativeProgram program,
        Gfx10Instruction[]? instructions)
    {
        var bindingLayout = "opaque";

        try
        {
            var records = NativeBindingMetadata.ReadArchiveResources(table: program.UsedResources);

            if (NativeTextureBlockLayout.TryReadCandidate(
                    program: program,
                    bindings: records,
                    layout: out var blockLayout,
                    outputRegister: out var outputRegister))
            {
                bindingLayout = blockLayout.IsLegacyLayout
                    ? "image-to-block"
                    : $"image-to-block-candidate:u{outputRegister}@{blockLayout.OutputOffset}:b5@{blockLayout.ConstantsOffset}";
            }
            else
            {
                bindingLayout = records.Length == 0
                    ? "none"
                    : "decoded";
            }

            foreach (var record in records)
            {
                bindings.WriteLine(
                    value: $"{hash}\t{index}\t{program.Stage}\t{record.Kind}\t{record.RootKind}\t"
                    + $"{record.Slot}\t{record.UserData}\t{record.Register}\t{record.TableDword}\t"
                    + $"{record.DescriptorDwords}\t{record.ShapeOrStride}");
            }
        }
        catch (InvalidDataException)
        {
            bindingLayout = "refused";
        }

        var decodeStatus = instructions == null
            ? "refused"
            : "decoded";

        Span<int> counts = stackalloc int[EncodingValueCount];
        counts.Clear();
        var rayIntersectionCount = 0;
        int? firstSensitiveOffset = null;

        if (instructions != null)
        {
            foreach (var instruction in instructions)
            {
                counts[index: (byte)instruction.Encoding]++;

                if (instruction.Encoding == Gfx10Encoding.Mimg
                    && instruction.Opcode is RayIntersection32 or RayIntersection64)
                {
                    rayIntersectionCount++;
                }

                if (instruction.Encoding == Gfx10Encoding.Vop3 && instruction.Opcode == TargetSensitiveMultiplyAdd)
                {
                    firstSensitiveOffset ??= instruction.Offset;
                }
            }
        }

        var targetEvidence = firstSensitiveOffset is int offset
            ? $"VOP3:0x{TargetSensitiveMultiplyAdd:X}@0x{offset:X}"
            : string.Empty;

        requirements.Write(
            value: $"{hash}\t{index}\t{program.Stage}\t{bindingLayout}\t{decodeStatus}\t"
            + $"{rayIntersectionCount}\t{targetEvidence}");

        foreach (var encoding in Encodings)
        {
            requirements.Write(value: '\t');

            if (instructions is not null)
            {
                requirements.Write(value: counts[index: (byte)encoding]);
            }
        }

        requirements.WriteLine();
    }

    internal static void WriteRoots(
        TextWriter writer,
        string rootLayoutHash,
        ReadOnlySpan<byte> layout)
    {
        NativeRootBinding[] roots;

        try
        {
            roots = NativeBindingMetadata.ReadArchiveRoots(layout: layout);
        }
        catch (InvalidDataException)
        {
            writer.WriteLine(value: $"{rootLayoutHash}\trefused\t\t\t\t\t\t\t");

            return;
        }

        if (roots.Length == 0)
        {
            writer.WriteLine(value: $"{rootLayoutHash}\tempty\t\t\t\t\t\t\t");

            return;
        }

        for (var rootIndex = 0; rootIndex < roots.Length; rootIndex++)
        {
            var root = roots[rootIndex];

            writer.WriteLine(
                value: $"{rootLayoutHash}\tdecoded\t{rootIndex}\t{root.Kind}\t"
                + $"{root.TableDword}\t{root.ScalarRegisterCount}\t{root.Register}\t{root.UserData}\t{root.Slot}");
        }
    }

    private static string FormatSignature(
        ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < SignatureHeaderBytes
            || Read(
                bytes: bytes,
                offset: sizeof(uint))
            != SignatureHeaderBytes)
        {
            return "opaque";
        }

        var count = Read(
            bytes: bytes,
            offset: 0);

        var tableEnd = SignatureHeaderBytes + (long)count * SignatureElementBytes;

        if (count > MaximumSignatureElements || tableEnd > bytes.Length)
        {
            return "opaque";
        }

        var shape = new StringBuilder();

        for (var index = 0; index < count; index++)
        {
            var entry = bytes.Slice(
                start: SignatureHeaderBytes + index * SignatureElementBytes,
                length: SignatureElementBytes);

            var nameOffset = Read(
                bytes: entry,
                offset: 4);

            if (nameOffset < tableEnd || nameOffset >= bytes.Length)
            {
                return "opaque";
            }

            var name = bytes[(int)nameOffset..];
            var length = name.IndexOf(value: (byte)0);

            if (length is <= 0 or > 64)
            {
                return "opaque";
            }

            foreach (var character in name[..length])
            {
                if (character is not (>= (byte)'0' and <= (byte)'9'
                    or >= (byte)'A' and <= (byte)'Z'
                    or >= (byte)'a' and <= (byte)'z'
                    or (byte)'_'))
                {
                    return "opaque";
                }
            }

            if (index != 0)
            {
                shape.Append(value: ',');
            }

            shape.Append(
                handler:
                $"{Encoding.ASCII.GetString(bytes: name[..length])}{Read(bytes: entry, offset: 8)}@{Read(bytes: entry, offset: 20)}"
                + $":type{Read(bytes: entry, offset: 16)}:mask{entry[index: 24]:X2}:used{entry[index: 25]:X2}:stream{Read(bytes: entry, offset: 0)}");
        }

        return count == 0
            ? "empty"
            : shape.ToString();
    }

    private static uint Read(
        ReadOnlySpan<byte> bytes,
        int offset)
    {
        return BinaryPrimitives.ReadUInt32LittleEndian(source: bytes[offset..]);
    }
}
