// /*
//  * @file HleRegistry.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.HLE\Runtime\HleRegistry.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using IraRationis.HLE.Runtime.Models;

namespace IraRationis.HLE.Runtime;

public sealed class HleRegistry
{
    private readonly HleModule[] _modules;

    public HleRegistry(
        IEnumerable<HleModule> modules)
    {
        _modules = modules.ToArray();

        foreach (var module in _modules)
        {
            var names = new HashSet<string>(comparer: StringComparer.Ordinal);

            foreach (var export in module.Exports)
            {
                if (!names.Add(item: export.Name) || export.Address == 0)
                {
                    throw new ArgumentException(
                        message: $"Invalid export {module.Name}!{export.Name}.",
                        paramName: nameof(modules));
                }
            }
        }
    }

    public nuint? Lookup(
        string dll,
        string symbol)
    {
        foreach (var module in _modules)
        {
            if (!module.Serves(dll: dll))
            {
                continue;
            }

            foreach (var export in module.Exports)
            {
                if (string.Equals(
                        a: export.Name,
                        b: symbol,
                        comparisonType: StringComparison.Ordinal))
                {
                    return export.Address;
                }
            }
        }

        return null;
    }
}
