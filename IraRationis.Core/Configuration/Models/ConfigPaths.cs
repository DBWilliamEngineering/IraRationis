// /*
//  * @file ConfigPaths.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Core\Configuration\Models\ConfigPaths.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

using System.Text.Json.Serialization;

namespace IraRationis.Core.Configuration.Models;

public sealed class ConfigPaths
{
    [JsonPropertyName(name: "game_dir")]
    public string? GameDirectory
    {
        get;

        set;
    }

    [JsonPropertyName(name: "cache_dir")]
    public string? CacheDirectory
    {
        get;

        set;
    }

    [JsonPropertyName(name: "data_dir")]
    public string? DataDirectory
    {
        get;

        set;
    }

    [JsonPropertyName(name: "test_titles")]
    public string[] TestTitles
    {
        get;

        set;
    } = [];
}
