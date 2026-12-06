// /*
//  * @file KnownBuilds.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Game\Builds\KnownBuilds.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

namespace IraRationis.Game.Builds;

public static class KnownBuilds
{
    // The upstream registry is intentionally empty at the reference revision.
    private static IReadOnlyList<KnownBuild> Builds
    {
        get;
    } = [];

    public static KnownBuild? Identify(
        string hash)
    {
        return Builds.FirstOrDefault(
            predicate: build => string.Equals(
                a: build.Blake3,
                b: hash,
                comparisonType: StringComparison.OrdinalIgnoreCase));
    }
}
