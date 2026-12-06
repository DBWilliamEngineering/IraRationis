// /*
//  * @file ShaderArchiveIndex.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Game\Archives\ShaderArchiveIndex.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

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

    public static ShaderArchiveIndex Build(
        ReadOnlyMemory<byte> archive,
        IReadOnlySet<ShaderProgramIdentity> requested)
    {
        ArgumentNullException.ThrowIfNull(argument: requested);

        if (archive.Length > MaximumArchiveBytes || requested.Count > MaximumRequestedPrograms)
        {
            throw new InvalidDataException(message: "Shader archive index exceeds its input budget.");
        }

        var index = new ShaderArchiveIndex();

        if (requested.Count == 0)
        {
            return index;
        }

        var recordCount = 0;
        var decodedBytes = 0L;

        // O(archive bytes + decoded shader bytes). Traverse all records to detect identity collisions.
        foreach (var record in Sgd5.Records(file: archive))
        {
            decodedBytes += record.UnpackedSize;

            if (++recordCount > MaximumRecordCount || decodedBytes > MaximumDecodedContainerBytes)
            {
                throw new InvalidDataException(
                    message: "Shader archive index exceeds its record or decoded byte budget.");
            }

            index.AddRecord(
                record: record,
                requested: requested);
        }

        return index;
    }

    public ShaderArchiveResolution Resolve(
        ShaderProgramIdentity identity,
        NativeShaderStage stage,
        out ShaderArchiveMatch? match)
    {
        match = null;

        if (!_matches.TryGetValue(
                key: identity,
                value: out var candidate))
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

    private void AddRecord(
        Sgd5Record record,
        IReadOnlySet<ShaderProgramIdentity> requested)
    {
        var container = record.Unpack();

        if (container is null
            || !container
                .AsSpan()
                .StartsWith(value: "DXBC"u8))
        {
            return;
        }

        IReadOnlyList<NativeProgram> programs;

        try
        {
            programs = NativeProgramReader.Read(container: ShaderContainer.Parse(memory: container));
        }
        catch (InvalidDataException)
        {
            return;
        }

        string? containerHash = null;

        for (var programIndex = 0; programIndex < programs.Count; programIndex++)
        {
            var program = programs[index: programIndex];

            if (!ShaderProgramIdentity.TryRead(
                    code: program.Code,
                    identity: out var identity)
                || !requested.Contains(item: identity))
            {
                continue;
            }

            containerHash ??= Convert.ToHexString(inArray: SHA256.HashData(source: container));
            var programHash = Convert.ToHexString(inArray: SHA256.HashData(source: program.Code));

            AddMatch(
                identity: identity,
                match: new ShaderArchiveMatch(
                    ArchiveOffset: record.Offset,
                    Name: record.Name,
                    Stage: program.Stage,
                    ProgramIndex: programIndex,
                    ContainerSha256: containerHash,
                    ProgramSha256: programHash,
                    Container: container));
        }
    }

    private void AddMatch(
        ShaderProgramIdentity identity,
        ShaderArchiveMatch match)
    {
        if (_matches.TryGetValue(
                key: identity,
                value: out var prior))
        {
            if (prior is not null
                && (prior.Stage != match.Stage
                    || prior.ProgramIndex != match.ProgramIndex
                    || prior.ContainerSha256 != match.ContainerSha256
                    || prior.ProgramSha256 != match.ProgramSha256))
            {
                _matches[key: identity] = null;
                _retainedBytes -= prior.Container.Length;
            }

            return;
        }

        if (match.Container.Length > MaximumRetainedContainerBytes - _retainedBytes)
        {
            throw new InvalidDataException(message: "Shader archive matches exceed the retained container budget.");
        }

        _matches.Add(
            key: identity,
            value: match);

        _retainedBytes += match.Container.Length;
    }
}
