// /*
//  * @file AssetPolicy.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Core\Assets\AssetPolicy.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

namespace IraRationis.Core.Assets;

public static class AssetPolicy
{
    public const string RootMarker = ".irx-root";

    public static string EnsureOutsideRepository(
        string path)
    {
        var resolved = ResolvePath(path: path);
        var current = new DirectoryInfo(path: resolved);

        while (current is not null)
        {
            if (File.Exists(
                    path: Path.Combine(
                        path1: current.FullName,
                        path2: RootMarker))
                || File.Exists(
                    path: Path.Combine(
                        path1: current.FullName,
                        path2: ".victory-root")))
            {
                throw new InvalidOperationException(
                    message: $"Game-derived data must remain outside the repository: {path}");
            }

            current = current.Parent;
        }

        return resolved;
    }

    private static string ResolvePath(
        string path)
    {
        var absolute = Path.GetFullPath(path: path);
        var root = Path.GetPathRoot(path: absolute)!;
        var relative = absolute[root.Length..];

        var parts =
            relative.Split(
                separator: [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
                options: StringSplitOptions.RemoveEmptyEntries);

        var current = root;

        foreach (var part in parts)
        {
            current = Path.Combine(
                path1: current,
                path2: part);

            var info = new DirectoryInfo(path: current);

            if (!Directory.Exists(path: current) || info.LinkTarget is null)
            {
                continue;
            }

            var target = info.ResolveLinkTarget(returnFinalTarget: true)
                ?? throw new IOException(message: $"Cannot resolve {current}.");

            current = target.FullName;
        }

        return Path.GetFullPath(path: current);
    }
}
