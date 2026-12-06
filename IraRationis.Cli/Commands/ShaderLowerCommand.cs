// /*
//  * @file ShaderLowerCommand.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Cli\Commands\ShaderLowerCommand.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

using System.Globalization;
using System.Security.Cryptography;
using IraRationis.Shaders.Compute;
using IraRationis.Shaders.Containers;
using IraRationis.Shaders.Native;

namespace IraRationis.Cli.Commands;

internal static class ShaderLowerCommand
{
    internal static int Execute(
        string[] args,
        TextWriter output)
    {
        if (args.Length is < 2 or > 3
            || (args.Length == 3
                && (!int.TryParse(
                        s: args[2],
                        provider: CultureInfo.InvariantCulture,
                        result: out var parsed)
                    || parsed < 0)))
        {
            output.WriteLine(value: "Usage: irx shader-lower <cdxil> <output.hlsl> [program-index]");

            return 2;
        }

        var input = Path.GetFullPath(path: args[0]);
        var destination = Path.GetFullPath(path: args[1]);

        if (input.Equals(
                value: destination,
                comparisonType: StringComparison.OrdinalIgnoreCase)
            || !Path
                .GetExtension(path: destination)
                .Equals(
                    value: ".hlsl",
                    comparisonType: StringComparison.OrdinalIgnoreCase)
            || new FileInfo(fileName: input).Length > 64L * 1024 * 1024)
        {
            throw new ArgumentException(message: "Invalid input extent or output path.");
        }

        var bytes = File.ReadAllBytes(path: input);
        var hash = Convert.ToHexString(inArray: SHA256.HashData(source: bytes));
        var programs = NativeProgramReader.Read(container: ShaderContainer.Parse(memory: bytes));

        var index = args.Length == 3
            ? int.Parse(
                s: args[2],
                provider: CultureInfo.InvariantCulture)
            : 0;

        if ((uint)index >= (uint)programs.Count)
        {
            throw new ArgumentOutOfRangeException(
                paramName: nameof(args),
                message: "Native program index is absent.");
        }

        var program = programs[index: index];

        try
        {
            if (NativeBlockProgramCompiler.IsSupportedContainer(hash: hash))
            {
                File.WriteAllText(
                    path: destination,
                    contents: NativeBlockProgramCompiler.Lower(
                        containerHash: hash,
                        program: program));

                output.WriteLine(
                    value: "Wrote experimental image-to-block HLSL; GPU output equivalence remains unverified.");

                return 0;
            }

            var source = WaveRegisterCompiler.Lower(
                code: program.Code,
                wave64: program.Wave64,
                vgprs: checked((int)Math.Max(
                    val1: program.VectorRegisters,
                    val2: 1U)));

            File.WriteAllText(
                path: destination,
                contents: source);

            output.WriteLine(value: "Wrote bounded register-wave HLSL; not a guest stage or validated DXIL artifact.");

            return 0;
        }
        catch (NotSupportedException ex)
        {
            output.WriteLine(value: ex.Message);

            return 1;
        }
    }
}
