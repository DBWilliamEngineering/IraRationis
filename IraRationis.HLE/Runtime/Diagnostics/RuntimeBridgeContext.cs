// /*
//  * @file RuntimeBridgeContext.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.HLE\Runtime\Diagnostics\RuntimeBridgeContext.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.Runtime.InteropServices;

namespace IraRationis.HLE.Runtime.Diagnostics;

internal static unsafe partial class RuntimeBridgeContext
{
    internal static string Describe(
        string titlePath)
    {
        uint packageNameLength = 0;

        var packageStatus = GetCurrentPackageFullName(
            packageNameLength: &packageNameLength,
            packageName: null);

        var titleDirectory = Path.GetDirectoryName(path: titlePath) ?? string.Empty;

        var hostManifest = File.Exists(
            path: Path.Combine(
                path1: AppContext.BaseDirectory,
                path2: "MicrosoftGame.config"));

        var titleManifest = File.Exists(
            path: Path.Combine(
                path1: titleDirectory,
                path2: "MicrosoftGame.config"));

        return $"hostExecutable={Environment.ProcessPath}; titleExecutable={titlePath}; "
            + $"hostManifestPresent={hostManifest}; titleManifestPresent={titleManifest}; "
            + $"packageIdentityStatus={packageStatus}; packageIdentityNameRead=False";
    }

    [LibraryImport(libraryName: "kernel32.dll"), DefaultDllImportSearchPaths(paths: DllImportSearchPath.System32)]
    private static partial int GetCurrentPackageFullName(
        uint* packageNameLength,
        char* packageName);
}
