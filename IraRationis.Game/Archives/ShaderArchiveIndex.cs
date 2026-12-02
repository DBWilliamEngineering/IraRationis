/*
 * @file ShaderArchiveIndex.cs
 * @description Resolves captured shader program keys to unique, identified archive containers.
 * @author Damon William
 * @date 2026-11-28
 */

using System.Security.Cryptography;
using IraRationis.Game.Archives.Models;
using IraRationis.Shaders.Containers;
using IraRationis.Shaders.Native;
using IraRationis.Shaders.Native.Models;

namespace IraRationis.Game.Archives;

public sealed class ShaderArchiveIndex
{
    public const int MaximumArchiveBytes = 512 * 1024 * 1024;
    public const int MaximumRequestedPrograms = 512;

    private const int MaximumRecordCount = 65_536;
    private const long MaximumDecodedContainerBytes = 512L * 1024 * 1024;
    private const int MaximumRetainedContainerBytes = 64 * 1024 * 1024;

    private readonly Dictionary<ShaderProgramIdentity, ShaderArchiveMatch?> _matches = new();
    private int _retainedBytes;

    private ShaderArchiveIndex()
    {
    }

    public static ShaderArchiveIndex Build(ReadOnlyMemory<byte> archive, IReadOnlySet<ShaderProgramIdentity> requested)
    {
        ArgumentNullException.ThrowIfNull(requested);

        if (archive.Length > MaximumArchiveBytes || requested.Count > MaximumRequestedPrograms)
        {
            throw new InvalidDataException("Shader archive index exceeds its input budget.");
        }

        var index = new ShaderArchiveIndex();

        if (requested.Count == 0)
        {
            return index;
        }

        var recordCount = 0;
        var decodedBytes = 0L;

        // O(archive bytes + decoded shader bytes). Traverse all records to detect identity collisions.
        foreach (var record in Sgd5.Records(archive))
        {
            decodedBytes += record.UnpackedSize;

            if (++recordCount > MaximumRecordCount || decodedBytes > MaximumDecodedContainerBytes)
            {
                throw new InvalidDataException("Shader archive index exceeds its record or decoded byte budget.");
            }

            index.AddRecord(record, requested);
        }

        return index;
    }

    public ShaderArchiveResolution Resolve(ShaderProgramIdentity identity, NativeShaderStage stage,
        out ShaderArchiveMatch? match)
    {
        match = null;

        if (!_matches.TryGetValue(identity, out var candidate))
        {
            return ShaderArchiveResolution.Missing;
        }

        if (candidate is null)
        {
            return ShaderArchiveResolution.Ambiguous;
        }

        if (candidate.Stage != stage)
        {
            return ShaderArchiveResolution.StageMismatch;
        }

        match = candidate;

        return ShaderArchiveResolution.Resolved;
    }

    private void AddRecord(Sgd5Record record, IReadOnlySet<ShaderProgramIdentity> requested)
    {
        var container = record.Unpack();

        if (container is null || !container.AsSpan().StartsWith("DXBC"u8))
        {
            return;
        }

        IReadOnlyList<NativeProgram> programs;

        try
        {
            programs = NativeProgramReader.Read(ShaderContainer.Parse(container));
        }
        catch (InvalidDataException)
        {
            return;
        }

        string? containerHash = null;

        for (var programIndex = 0; programIndex < programs.Count; programIndex++)
        {
            var program = programs[programIndex];

            if (!ShaderProgramIdentity.TryRead(program.Code, out var identity) || !requested.Contains(identity))
            {
                continue;
            }

            containerHash ??= Convert.ToHexString(SHA256.HashData(container));
            var programHash = Convert.ToHexString(SHA256.HashData(program.Code));
            AddMatch(identity, new ShaderArchiveMatch(record.Offset, record.Name, program.Stage, programIndex,
                containerHash, programHash, container));
        }
    }

    private void AddMatch(ShaderProgramIdentity identity, ShaderArchiveMatch match)
    {
        if (_matches.TryGetValue(identity, out var prior))
        {
            if (prior is not null && (prior.Stage != match.Stage || prior.ProgramIndex != match.ProgramIndex ||
                                      prior.ContainerSha256 != match.ContainerSha256
                                      || prior.ProgramSha256 != match.ProgramSha256))
            {
                _matches[identity] = null;
                _retainedBytes -= prior.Container.Length;
            }

            return;
        }

        if (match.Container.Length > MaximumRetainedContainerBytes - _retainedBytes)
        {
            throw new InvalidDataException("Shader archive matches exceed the retained container budget.");
        }

        _matches.Add(identity, match);
        _retainedBytes += match.Container.Length;
    }
}
