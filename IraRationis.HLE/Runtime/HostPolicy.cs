// /*
//  * @file HostPolicy.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.HLE\Runtime\HostPolicy.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using IraRationis.PE.Models;

namespace IraRationis.HLE.Runtime;

public sealed unsafe partial class HostPolicy
{
    private const uint LoadLibrarySearchSystem32 = 0x00000800;

    private static readonly Lock ModuleLoadGate = new();

    private static readonly ConcurrentDictionary<string, nint> LoadedModules = new(
        comparer: StringComparer.OrdinalIgnoreCase);

    // Default compatibility names are retained from Zettrox/ztrx, crates/victory-hle/src/host.rs.
    private static readonly string[] DefaultModuleRules =
    [
        "api-ms-win-core-*", "api-ms-win-eventing-*", "api-ms-win-security-*", "api-ms-win-crt-*",
        "kernel32.dll", "kernelbase.dll", "ntdll.dll", "ucrtbase.dll", "vcruntime140*", "msvcp140*",
        "ws2_32.dll", "bcrypt.dll", "crypt32.dll", "ncrypt.dll", "winhttp.dll", "sspicli.dll",
        "cabinet.dll", "avrt.dll", "ext-ms-win-rtcore-ntuser-*", "api-ms-win-shcore-*", "msvcp_win.dll",
        "ole32.dll", "advapi32.dll", "iphlpapi.dll", "dbghelp.dll", "xaudio2_9.dll", "mfplat.dll", "mfreadwrite.dll"
    ];

    private readonly HashSet<string> _exactModuleNames = [with(comparer: StringComparer.OrdinalIgnoreCase)];

    private readonly string[] _moduleFamilyPrefixes;

    public HostPolicy() : this(allow: DefaultModuleRules)
    {
    }

    public HostPolicy(
        IEnumerable<string> allow)
    {
        ArgumentNullException.ThrowIfNull(argument: allow);

        var families = new List<string>();

        foreach (var rule in allow)
        {
            if (rule.EndsWith(value: '*'))
            {
                families.Add(item: rule[..^1]);
            }
            else
            {
                _exactModuleNames.Add(item: rule);
            }
        }

        _moduleFamilyPrefixes = [.. families];
    }

    public bool Allows(
        string dll)
    {
        if (_exactModuleNames.Contains(item: dll))
        {
            return true;
        }

        foreach (var prefix in _moduleFamilyPrefixes)
        {
            if (dll
                .AsSpan()
                .StartsWith(
                    value: prefix,
                    comparisonType: StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    public nuint? Resolve(
        string dll,
        ImportSymbol symbol)
    {
        if (!OperatingSystem.IsWindows()
            || string.IsNullOrEmpty(value: dll)
            || dll
                .AsSpan()
                .IndexOfAny(values: "\0/\\:")
            >= 0
            || !Allows(dll: dll)
            || symbol.Name?.Contains(value: '\0') == true)
        {
            return null;
        }

        var module = GetOrLoadModule(dll: dll);

        if (module == 0)
        {
            return null;
        }

        var address = symbol.Name is { } name
            ? GetProcAddressByName(
                module: module,
                name: name)
            : GetProcAddressByOrdinal(
                module: module,
                ordinal: (byte*)symbol.HintOrOrdinal);

        return address == 0
            ? null
            : (nuint)address;
    }

    private static nint GetOrLoadModule(
        string dll)
    {
        if (LoadedModules.TryGetValue(
                key: dll,
                value: out var module))
        {
            return module;
        }

        lock (ModuleLoadGate)
        {
            if (LoadedModules.TryGetValue(
                    key: dll,
                    value: out module))
            {
                return module;
            }

            module = LoadLibraryExW(
                fileName: dll,
                file: 0,
                flags: LoadLibrarySearchSystem32);

            if (module != 0)
            {
                LoadedModules[key: dll] = module;
            }

            return module;
        }
    }

    [LibraryImport(
         libraryName: "kernel32.dll",
         StringMarshalling = StringMarshalling.Utf16), DefaultDllImportSearchPaths(paths: DllImportSearchPath.System32)]
    private static partial nint LoadLibraryExW(
        string fileName,
        nint file,
        uint flags);

    [LibraryImport(
         libraryName: "kernel32.dll",
         EntryPoint = "GetProcAddress"), DefaultDllImportSearchPaths(paths: DllImportSearchPath.System32)]
    private static partial nint GetProcAddressByOrdinal(
        nint module,
        byte* ordinal);

    [LibraryImport(
         libraryName: "kernel32.dll",
         EntryPoint = "GetProcAddress",
         StringMarshalling = StringMarshalling.Utf8), DefaultDllImportSearchPaths(paths: DllImportSearchPath.System32)]
    private static partial nint GetProcAddressByName(
        nint module,
        string name);
}
