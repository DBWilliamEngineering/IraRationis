// /*
//  * @file TrustedDxcCompiler.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Shaders\TrustedDxcCompiler.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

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

    public static int Compile(
        string compilerPath,
        string sourcePath,
        string profile,
        string cacheRoot,
        string outputPath)
    {
        compilerPath = Path.GetFullPath(path: compilerPath);
        sourcePath = Path.GetFullPath(path: sourcePath);
        outputPath = Path.GetFullPath(path: outputPath);

        var stage = profile.Length == 6 && profile[2..5] == "_6_" && char.IsAsciiDigit(c: profile[index: 5])
            ? profile[..2] switch
            {
                "ps" => 0, "vs" => 1, "gs" => 2, "hs" => 3, "ds" => 4, "cs" => 5, "ms" => 13, "as" => 14, var _ => -1
            }
            : -1;

        if (stage < 0
            || !Path
                .GetFileName(path: compilerPath)
                .Equals(
                    value: "dxc.exe",
                    comparisonType: StringComparison.OrdinalIgnoreCase)
            || !Path
                .GetExtension(path: outputPath)
                .Equals(
                    value: ".dxil",
                    comparisonType: StringComparison.OrdinalIgnoreCase)
            || sourcePath.Equals(
                value: outputPath,
                comparisonType: StringComparison.OrdinalIgnoreCase)
            || new FileInfo(fileName: sourcePath).Length > SourceLimit)
        {
            throw new ArgumentException(
                message:
                "Require trusted dxc.exe, self-contained HLSL <=1 MiB, stage 6.x profile and distinct .dxil output.");
        }

        var source = File.ReadAllBytes(path: sourcePath);

        if (source
                .AsSpan()
                .IndexOf(value: (byte)'#')
            >= 0
            || source.Length == 0
            || source.Length > SourceLimit)
        {
            throw new InvalidDataException(message: "Preprocessor-free source required for this cache contract.");
        }

        var toolDirectory = Path.GetDirectoryName(path: compilerPath)!;
        using var hash = IncrementalHash.CreateHash(hashAlgorithm: HashAlgorithmName.SHA256);
        hash.AppendData(data: "IRX-DXC-DXIL-v1\0main\0-O3\0-Ges\0"u8);

        foreach (var tool in new[]
                 {
                     compilerPath, Path.Combine(
                         path1: toolDirectory,
                         path2: "dxcompiler.dll"),
                     Path.Combine(
                         path1: toolDirectory,
                         path2: "dxil.dll")
                 })
        {
            using var stream = File.OpenRead(path: tool);
            hash.AppendData(data: SHA256.HashData(source: stream));
        }

        hash.AppendData(data: Encoding.ASCII.GetBytes(s: profile + "\0"));
        hash.AppendData(data: source);
        var key = hash.GetHashAndReset();
        var identity = Convert.ToHexString(inArray: key);

        var directory = Path.Combine(
            path1: Path.GetFullPath(path: cacheRoot),
            path2: "host-dxil-v1",
            path3: identity[..2]);

        var path = Path.Combine(
            path1: directory,
            path2: identity + ".irxdxil");

        var bytes = ShaderWorkbenchArtifact.Read(
            path: path,
            key: key,
            magic: "IRXDXL01"u8,
            limit: BytecodeLimit);

        if (bytes is not null
            && Valid(
                data: bytes,
                stage: stage,
                minor: profile[index: 5] - '0'))
        {
            using var hit = ShaderWork.Begin(
                operation: "DXIL-cache-hit",
                identity: identity,
                profile: profile,
                workload: bytes.Length);

            WriteOutput(data: bytes);
            hit?.Complete();

            return 0;
        }

        // No inherited includes or command shell. Native compiler diagnostics go directly to the console.
        var temporary = Directory.CreateTempSubdirectory(prefix: "irx-dxc-");

        try
        {
            var input = Path.Combine(
                path1: temporary.FullName,
                path2: "input.hlsl");

            var output = Path.Combine(
                path1: temporary.FullName,
                path2: "output.dxil");

            File.WriteAllBytes(
                path: input,
                bytes: source);

            var start = new ProcessStartInfo(fileName: compilerPath)
                { UseShellExecute = false, WorkingDirectory = temporary.FullName };

            foreach (var argument in new[] { "-E", "main", "-T", profile, "-O3", "-Ges", "-Fo", output, input })
            {
                start.ArgumentList.Add(item: argument);
            }

            using (var work = ShaderWork.Begin(
                       operation: "DXC-O3",
                       identity: identity,
                       profile: profile,
                       workload: source.Length))
            {
                using (var process = Process.Start(startInfo: start)
                       ?? throw new InvalidOperationException(message: "DXC failed to start."))
                {
                    if (!process.WaitForExit(milliseconds: 180000))
                    {
                        Console.Error.WriteLine($"[shader-dxc] timeout; profile={profile}; key={identity}; limitMs=180000.");
                        try
                        {
                            process.Kill(entireProcessTree: true);
                        }
                        catch (InvalidOperationException) when (process.HasExited)
                        {
                            // The child exited between the timeout and the kill request.
                        }
                        if (!process.WaitForExit(milliseconds: 10000))
                        {
                            throw new IOException("DXC did not terminate after timeout.");
                        }
                        return 1;
                    }

                    if (process.ExitCode != 0)
                    {
                        return 1;
                    }

                    work?.Complete();
                }
            }

            using var validation = ShaderWork.Begin(
                operation: "DXIL-structural-validation",
                identity: identity,
                profile: profile);

            if (!File.Exists(path: output) || new FileInfo(fileName: output).Length > BytecodeLimit)
            {
                return 1;
            }

            bytes = File.ReadAllBytes(path: output);

            if (!Valid(
                    data: bytes,
                    stage: stage,
                    minor: profile[index: 5] - '0'))
            {
                return 1;
            }

            validation?.Complete();

            ShaderWorkbenchArtifact.Write(
                directory: directory,
                path: path,
                key: key,
                magic: "IRXDXL01"u8,
                payload: bytes,
                limit: BytecodeLimit,
                byteLimit: 32L << 20);

            WriteOutput(data: bytes);

            return 0;
        }
        finally
        {
            temporary.Delete(recursive: true);
        }

        void WriteOutput(
            byte[] data)
        {
            Directory.CreateDirectory(path: Path.GetDirectoryName(path: outputPath)!);

            File.WriteAllBytes(
                path: outputPath,
                bytes: data);
        }
    }

    private static bool Valid(
        byte[] data,
        int stage,
        int minor)
    {
        try
        {
            if (data.Length < 32
                || BinaryPrimitives.ReadUInt32LittleEndian(source: data.AsSpan(start: 24)) != (uint)data.Length)
            {
                return false;
            }

            var part = ShaderContainer
                .Parse(memory: data)
                .Part(fourCc: "DXIL");

            if (part is null || part.Data.Length < 24)
            {
                return false;
            }

            var version = BinaryPrimitives.ReadUInt32LittleEndian(source: part.Data.Span);

            return version >> 16 == (uint)stage
                && ((version >> 4) & 15U) == 6
                && (version & 15U) == (uint)minor
                && part
                    .Data.Span.Slice(
                        start: 8,
                        length: 4)
                    .SequenceEqual(other: "DXIL"u8);
        }
        catch (Exception exception) when (exception is InvalidDataException or ArgumentException or OverflowException)
        {
            return false;
        }
    }
}
