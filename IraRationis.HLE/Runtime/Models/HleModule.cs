// /*
//  * @file HleModule.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.HLE\Runtime\Models\HleModule.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

namespace IraRationis.HLE.Runtime.Models;

public sealed record HleModule(
    string Name,
    IReadOnlyList<string> Dlls,
    IReadOnlyList<HleExport> Exports)
{
    public bool Serves(
        string dll)
    {
        foreach (var pattern in Dlls)
        {
            if (pattern.EndsWith(value: '*'))
            {
                if (dll
                    .AsSpan()
                    .StartsWith(
                        value: pattern.AsSpan(
                            start: 0,
                            length: pattern.Length - 1),
                        comparisonType: StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            else if (string.Equals(
                         a: dll,
                         b: pattern,
                         comparisonType: StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }
}
