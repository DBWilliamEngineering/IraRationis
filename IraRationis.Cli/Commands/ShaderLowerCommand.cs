// SPDX-License-Identifier: GPL-3.0-or-later

using System.Globalization;
using System.Security.Cryptography;
using IraRationis.Shaders.Compute;
using IraRationis.Shaders.Containers;
using IraRationis.Shaders.Native;

namespace IraRationis.Cli.Commands;

internal static class ShaderLowerCommand
{
    internal static int Execute(string[] args, TextWriter output)
    {
        if (args.Length is < 2 or > 3 || (args.Length == 3 &&
                                          (!int.TryParse(args[2], CultureInfo.InvariantCulture, out var parsed)
                                           || parsed < 0)))
        {
            output.WriteLine("Usage: irx shader-lower <cdxil> <output.hlsl> [program-index]");

            return 2;
        }

        var input = Path.GetFullPath(args[0]);
        var destination = Path.GetFullPath(args[1]);

        if (input.Equals(destination, StringComparison.OrdinalIgnoreCase) ||
            !Path.GetExtension(destination).Equals(".hlsl", StringComparison.OrdinalIgnoreCase) ||
            new FileInfo(input).Length > 64L * 1024 * 1024)
        {
            throw new ArgumentException("Invalid input extent or output path.");
        }

        var bytes = File.ReadAllBytes(input);
        var hash = Convert.ToHexString(SHA256.HashData(bytes));
        var programs = NativeProgramReader.Read(ShaderContainer.Parse(bytes));
        var index = args.Length == 3 ? int.Parse(args[2], CultureInfo.InvariantCulture) : 0;

        if ((uint)index >= (uint)programs.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(args), "Native program index is absent.");
        }

        var program = programs[index];

        try
        {
            if (NativeBlockProgramCompiler.IsSupportedContainer(hash))
            {
                File.WriteAllText(destination, NativeBlockProgramCompiler.Lower(hash, program));
                output.WriteLine("Wrote experimental image-to-block HLSL; GPU output equivalence remains unverified.");

                return 0;
            }

            var source = WaveRegisterCompiler.Lower(program.Code, program.Wave64,
                checked((int)Math.Max(program.VectorRegisters, 1U)));
            File.WriteAllText(destination, source);
            output.WriteLine("Wrote bounded register-wave HLSL; not a guest stage or validated DXIL artifact.");

            return 0;
        }
        catch (NotSupportedException ex)
        {
            output.WriteLine(ex.Message);

            return 1;
        }
    }
}
