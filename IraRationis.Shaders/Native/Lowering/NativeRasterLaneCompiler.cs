using System.Text;

namespace IraRationis.Shaders.Native.Lowering;

/// <summary>Stage adapters for a verified authored float4 input/output ABI. These emit real
/// executable stage code from GFX10 instructions, but are not guest signature or interpolation discovery.</summary>
public static class NativeRasterLaneCompiler
{
    private const string Interface = "struct RasterVaryings { float4 Position:SV_Position; float4 Color:COLOR0; float4 UV:TEXCOORD0; };";

    public static string LowerVertex(ReadOnlySpan<byte> code, int vectorRegisters)
    {
        // v0..v3 position, v4..v7 color, v8..v11 UV. POS0, PARAM0, PARAM1.
        var exports = new NativeRasterExports([12, 32, 33]);
        var body = LowerBody(code, vectorRegisters, exports, 12);
        var source = new StringBuilder(body.Length + 1024);
        source.AppendLine(Interface);
        source.AppendLine("RasterVaryings main(float4 position:POSITION, float4 color:COLOR, float4 uv:TEXCOORD) {");
        EmitInputs(source, "position", 0);
        EmitInputs(source, "color", 4);
        EmitInputs(source, "uv", 8);
        source.AppendLine(body);
        source.AppendLine("RasterVaryings result;");
        // Only diagnostic authored input; any unexpected failure clips the vertex,
        // which cannot satisfy the nonzero readback fixture. Never a guest success.
        source.AppendLine("if(laneStatus!=1u) { result.Position=float4(2,2,2,1); result.Color=0; result.UV=0; return result; }");
        source.AppendLine("result.Position=asfloat(uint4(laneOutput0,laneOutput1,laneOutput2,laneOutput3));");
        source.AppendLine("result.Color=asfloat(uint4(laneOutput4,laneOutput5,laneOutput6,laneOutput7));");
        source.AppendLine("result.UV=asfloat(uint4(laneOutput8,laneOutput9,laneOutput10,laneOutput11)); return result; }");
        return source.ToString();
    }

    public static string LowerPixel(ReadOnlySpan<byte> code, int vectorRegisters)
    {
        // v0..v3 interpolated color, v4..v7 UV. MRT0 only.
        var exports = new NativeRasterExports([0]);
        var body = LowerBody(code, vectorRegisters, exports, 8);
        var source = new StringBuilder(body.Length + 1024);
        source.AppendLine(Interface);
        source.AppendLine("float4 main(RasterVaryings input):SV_Target0 {");
        EmitInputs(source, "input.Color", 0);
        EmitInputs(source, "input.UV", 4);
        source.AppendLine(body);
        source.AppendLine("if(laneStatus!=1u) { discard; }");
        source.AppendLine("return asfloat(uint4(laneOutput0,laneOutput1,laneOutput2,laneOutput3)); }");
        return source.ToString();
    }

    private static string LowerBody(ReadOnlySpan<byte> code, int vectorRegisters, NativeRasterExports exports, int inputs)
    {
        var registers = new int[inputs];
        for (var index = 0; index < inputs; index++)
        {
            registers[index] = NativeLaneDecoder.VectorBase + index;
        }
        return NativeIntegerLaneCompiler.LowerBody(code, vectorRegisters, registers,
            exports.OutputRegisters(), 2048, exports);
    }

    private static void EmitInputs(StringBuilder source, string name, int start)
    {
        for (var channel = 0; channel < 4; channel++)
        {
            source.AppendLine($"uint {NativeIntegerLaneCompiler.Input(start + channel)}=asuint({name}[{channel}]);");
        }
    }
}
