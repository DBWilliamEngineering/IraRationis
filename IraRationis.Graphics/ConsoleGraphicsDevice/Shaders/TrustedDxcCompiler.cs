// SPDX-License-Identifier: GPL-3.0-or-later

using System.Buffers.Binary;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using IraRationis.Shaders.Containers;
using IraRationis.Shaders.Diagnostics;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

// Explicit, trusted self-contained HLSL only. Not a guest shader translation route.
public static class TrustedDxcCompiler
{
    private const int SourceLimit = 1024 * 1024;
    private const int BytecodeLimit = 16 * 1024 * 1024;

    public static int Compile(string compilerPath, string sourcePath, string profile, string cacheRoot,
        string outputPath)
    {
        compilerPath = Path.GetFullPath(compilerPath);
        sourcePath = Path.GetFullPath(sourcePath);
        outputPath = Path.GetFullPath(outputPath);
        var stage = profile.Length == 6 && profile[2..5] == "_6_" && char.IsAsciiDigit(profile[5])
            ? profile[..2] switch
            {
                "ps" => 0, "vs" => 1, "gs" => 2, "hs" => 3, "ds" => 4, "cs" => 5, "ms" => 13, "as" => 14, _ => -1
            }
            : -1;

        if (stage < 0 || !Path.GetFileName(compilerPath).Equals("dxc.exe", StringComparison.OrdinalIgnoreCase) ||
            !Path.GetExtension(outputPath).Equals(".dxil", StringComparison.OrdinalIgnoreCase) ||
            sourcePath.Equals(outputPath, StringComparison.OrdinalIgnoreCase)
            || new FileInfo(sourcePath).Length > SourceLimit)
        {
            throw new ArgumentException(
                "Require trusted dxc.exe, self-contained HLSL <=1 MiB, stage 6.x profile and distinct .dxil output.");
        }

        var source = File.ReadAllBytes(sourcePath);

        if (source.AsSpan().IndexOf((byte)'#') >= 0 || source.Length == 0 || source.Length > SourceLimit)
        {
            throw new InvalidDataException("Preprocessor-free source required for this cache contract.");
        }

        var toolDirectory = Path.GetDirectoryName(compilerPath)!;
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData("IRX-DXC-DXIL-v1\0main\0-O3\0-Ges\0"u8);

        foreach (var tool in new[]
                 {
                     compilerPath, Path.Combine(toolDirectory, "dxcompiler.dll"),
                     Path.Combine(toolDirectory, "dxil.dll")
                 })
        {
            using var stream = File.OpenRead(tool);
            hash.AppendData(SHA256.HashData(stream));
        }

        hash.AppendData(Encoding.ASCII.GetBytes(profile + "\0"));
        hash.AppendData(source);
        var key = hash.GetHashAndReset();
        var identity = Convert.ToHexString(key);
        var directory = Path.Combine(Path.GetFullPath(cacheRoot), "host-dxil-v1", identity[..2]);
        var path = Path.Combine(directory, identity + ".irxdxil");
        var bytes = ShaderWorkbenchArtifact.Read(path, key, "IRXDXL01"u8, BytecodeLimit);

        if (bytes is not null && Valid(bytes, stage, profile[5] - '0'))
        {
            using var hit = ShaderWork.Begin("DXIL-cache-hit", identity, profile, bytes.Length);
            WriteOutput(bytes);
            hit?.Complete();

            return 0;
        }

        // No inherited includes or command shell. Native compiler diagnostics go directly to the console.
        var temporary = Directory.CreateTempSubdirectory("irx-dxc-");

        try
        {
            var input = Path.Combine(temporary.FullName, "input.hlsl");
            var output = Path.Combine(temporary.FullName, "output.dxil");
            File.WriteAllBytes(input, source);
            var start = new ProcessStartInfo(compilerPath)
                { UseShellExecute = false, WorkingDirectory = temporary.FullName };

            foreach (var argument in new[] { "-E", "main", "-T", profile, "-O3", "-Ges", "-Fo", output, input })
            {
                start.ArgumentList.Add(argument);
            }

            using (var work = ShaderWork.Begin("DXC-O3", identity, profile, source.Length))
            using (var process = Process.Start(start) ?? throw new InvalidOperationException("DXC failed to start."))
            {
                process.WaitForExit();

                if (process.ExitCode != 0)
                {
                    return 1;
                }

                work?.Complete();
            }

            using var validation = ShaderWork.Begin("DXIL-structural-validation", identity, profile);

            if (!File.Exists(output) || new FileInfo(output).Length > BytecodeLimit)
            {
                return 1;
            }

            bytes = File.ReadAllBytes(output);

            if (!Valid(bytes, stage, profile[5] - '0'))
            {
                return 1;
            }

            validation?.Complete();
            ShaderWorkbenchArtifact.Write(directory, path, key, "IRXDXL01"u8, bytes, BytecodeLimit, 32L << 20);
            WriteOutput(bytes);

            return 0;
        }
        finally
        {
            temporary.Delete(true);
        }

        void WriteOutput(byte[] data)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
            File.WriteAllBytes(outputPath, data);
        }
    }

    private static bool Valid(byte[] data, int stage, int minor)
    {
        try
        {
            if (data.Length < 32 || BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(24)) != (uint)data.Length)
            {
                return false;
            }

            var part = ShaderContainer.Parse(data).Part("DXIL");

            if (part is null || part.Data.Length < 24)
            {
                return false;
            }

            var version = BinaryPrimitives.ReadUInt32LittleEndian(part.Data.Span);

            return version >> 16 == (uint)stage && ((version >> 4) & 15U) == 6 && (version & 15U) == (uint)minor &&
                   part.Data.Span.Slice(8, 4).SequenceEqual("DXIL"u8);
        }
        catch (Exception exception) when (exception is InvalidDataException or ArgumentException or OverflowException)
        {
            return false;
        }
    }
}
