// /*
//  * @file ConfigDocument.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Core\Configuration\Models\ConfigDocument.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

using System.Text.Json.Serialization;

namespace IraRationis.Core.Configuration.Models;

public sealed class ConfigDocument
{
    [JsonPropertyName(name: "paths")]
    public ConfigPaths Paths
    {
        get;

        set;
    } = new();
}
