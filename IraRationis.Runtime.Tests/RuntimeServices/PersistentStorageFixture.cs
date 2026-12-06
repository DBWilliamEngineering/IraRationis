// /*
//  * @file PersistentStorageFixture.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Runtime.Tests\RuntimeServices\PersistentStorageFixture.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

namespace IraRationis.Runtime.Tests.RuntimeServices;

internal sealed class PersistentStorageFixture : IDisposable
{
    private readonly string _temporaryRoot = Path
        .GetFullPath(path: Path.GetTempPath())
        .TrimEnd(trimChar: Path.DirectorySeparatorChar);

    internal PersistentStorageFixture()
    {
        DirectoryPath = Path.Combine(
            path1: _temporaryRoot,
            path2: "irx-pls-contract-"
            + Guid
                .NewGuid()
                .ToString(format: "N"));

        Directory.CreateDirectory(path: DirectoryPath);
    }

    internal string DirectoryPath
    {
        get;
    }

    public void Dispose()
    {
        var resolved = Path.GetFullPath(path: DirectoryPath);

        if (!string.Equals(
                a: Path.GetDirectoryName(path: resolved),
                b: _temporaryRoot,
                comparisonType: StringComparison.OrdinalIgnoreCase)
            || !Path
                .GetFileName(path: resolved)
                .StartsWith(
                    value: "irx-pls-contract-",
                    comparisonType: StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                message: "Persistent-storage fixture cleanup escaped its owned temporary directory.");
        }

        if (Directory.Exists(path: resolved))
        {
            Directory.Delete(
                path: resolved,
                recursive: true);
        }
    }
}
