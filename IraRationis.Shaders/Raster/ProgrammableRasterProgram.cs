// /*
//  * @file ProgrammableRasterProgram.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Shaders\Raster\ProgrammableRasterProgram.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.Numerics;
using System.Text;
using IraRationis.Shaders.Raster.Models;

namespace IraRationis.Shaders.Raster;

/// <summary>
///     Bounded, independently authored float4 graphics IR. Stage interfaces are fixed;
///     the expressions producing position, color, UV and target color are programmable.
///     This is not a console shader decoder.
/// </summary>
public sealed class ProgrammableRasterProgram
{
    private const int MaximumNodes = 128;

    private const string Varyings =
        "struct Varyings { float4 Position : SV_Position; float4 Color : COLOR0; float4 UV : TEXCOORD0; };\n";

    private readonly RasterNode[] _pixel;

    private readonly int _position, _color, _uv, _target;

    private readonly RasterNode[] _vertex;

    public ProgrammableRasterProgram(
        ReadOnlySpan<RasterNode> vertex,
        int position,
        int color,
        int textureCoordinateExpression,
        ReadOnlySpan<RasterNode> pixel,
        int target)
    {
        _vertex = Validate(
            nodes: vertex,
            pixel: false);

        _pixel = Validate(
            nodes: pixel,
            pixel: true);

        _position = ValidateOutput(
            output: position,
            count: _vertex.Length);

        _color = ValidateOutput(
            output: color,
            count: _vertex.Length);

        _uv = ValidateOutput(
            output: textureCoordinateExpression,
            count: _vertex.Length);

        _target = ValidateOutput(
            output: target,
            count: _pixel.Length);
    }

    private static int ValidateOutput(
        int output,
        int count)
    {
        if ((uint)output >= (uint)count)
        {
            throw new ArgumentOutOfRangeException(paramName: nameof(output));
        }

        return output;
    }

    private static RasterNode[] Validate(
        ReadOnlySpan<RasterNode> nodes,
        bool pixel)
    {
        if (nodes.IsEmpty || nodes.Length > MaximumNodes)
        {
            throw new ArgumentException(
                message: "Invalid graphics expression count.",
                paramName: nameof(nodes));
        }

        var snapshot = nodes.ToArray();

        for (var index = 0; index < snapshot.Length; index++)
        {
            var node = snapshot[index];

            switch (node.Operation)
            {
                case RasterExpression.Position:
                case RasterExpression.Color:
                case RasterExpression.TexCoord:

                    break;

                case RasterExpression.Constant:

                    if (!Finite(value: node.Constant))
                    {
                        throw new ArgumentException(
                            message: "Nonfinite graphics constant.",
                            paramName: nameof(nodes));
                    }

                    break;

                case RasterExpression.Add:
                case RasterExpression.Subtract:
                case RasterExpression.Multiply:

                    ValidateOutput(
                        output: node.Left,
                        count: index);

                    ValidateOutput(
                        output: node.Right,
                        count: index);

                    break;

                case RasterExpression.Saturate:

                    ValidateOutput(
                        output: node.Left,
                        count: index);

                    break;

                case RasterExpression.Sample when pixel:

                    ValidateOutput(
                        output: node.Left,
                        count: index);

                    break;

                default:

                    throw new NotSupportedException(message: "Unsupported graphics expression or shader stage.");
            }
        }

        return snapshot;
    }

    public static bool Finite(
        Vector4 value)
    {
        return float.IsFinite(f: value.X)
            && float.IsFinite(f: value.Y)
            && float.IsFinite(f: value.Z)
            && float.IsFinite(f: value.W);
    }

    public string EmitVertex()
    {
        var source = new StringBuilder(value: Varyings);

        source.AppendLine(
            value: "struct Vertex { float4 Position : POSITION0; float4 Color : COLOR0; float4 UV : TEXCOORD0; };");

        source.AppendLine(value: "Varyings main(Vertex input)\n{");

        EmitNodes(
            source: source,
            nodes: _vertex);

        source.AppendLine(value: "    Varyings result;");
        source.AppendLine(handler: $"    result.Position = v{_position};");
        source.AppendLine(handler: $"    result.Color = v{_color};");
        source.AppendLine(handler: $"    result.UV = v{_uv};");
        source.AppendLine(value: "    return result;\n}");

        return source.ToString();
    }

    public string EmitPixel()
    {
        var source = new StringBuilder(value: Varyings);

        source.AppendLine(value: "Texture2D<float4> Image : register(t0);");
        source.AppendLine(value: "SamplerState ImageSampler : register(s0);");
        source.AppendLine(value: "float4 main(Varyings input) : SV_Target0\n{");

        EmitNodes(
            source: source,
            nodes: _pixel);

        source.AppendLine(handler: $"    return v{_target};\n}}");

        return source.ToString();
    }

    private static void EmitNodes(
        StringBuilder source,
        ReadOnlySpan<RasterNode> nodes)
    {
        for (var index = 0; index < nodes.Length; index++)
        {
            var node = nodes[index: index];

            var expression = node.Operation switch
            {
                RasterExpression.Position => "input.Position",
                RasterExpression.Color => "input.Color",
                RasterExpression.TexCoord => "input.UV",
                RasterExpression.Constant => ConstantExpression(value: node.Constant),
                RasterExpression.Add => $"v{node.Left} + v{node.Right}",
                RasterExpression.Subtract => $"v{node.Left} - v{node.Right}",
                RasterExpression.Multiply => $"v{node.Left} * v{node.Right}",
                RasterExpression.Saturate => $"saturate(v{node.Left})",
                RasterExpression.Sample => $"Image.Sample(ImageSampler, v{node.Left}.xy)",
                var _ => throw new InvalidOperationException(message: "Invalid graphics expression.")
            };

            source.AppendLine(handler: $"    precise float4 v{index} = {expression};");
        }
    }

    private static string ConstantExpression(
        Vector4 value)
    {
        return $"asfloat(uint4(0x{BitConverter.SingleToUInt32Bits(value: value.X):X8}u,"
            + $"0x{BitConverter.SingleToUInt32Bits(value: value.Y):X8}u,"
            + $"0x{BitConverter.SingleToUInt32Bits(value: value.Z):X8}u,"
            + $"0x{BitConverter.SingleToUInt32Bits(value: value.W):X8}u))";
    }
}
