// /*
//  * @file ConfigContext.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Core\Configuration\ConfigContext.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

using IraRationis.Core.Configuration.Models;
using Tomlyn;
using Tomlyn.Serialization;

namespace IraRationis.Core.Configuration;

[TomlSerializable(type: typeof(ConfigDocument))]
internal partial class ConfigContext : TomlSerializerContext
{
    public ConfigContext(
        TomlTypeInfo<ConfigDocument>? configDocument,
        TomlTypeInfo<ConfigPaths>? configPaths,
        TomlTypeInfo<string>? stringTypeInfo,
        TomlTypeInfo<string[]>? stringArray)
    {
        _ConfigDocument = configDocument;
        _ConfigPaths = configPaths;
        _String = stringTypeInfo;
        _StringArray = stringArray;
    }

    public ConfigContext(
        TomlSerializerOptions options,
        TomlTypeInfo<ConfigDocument>? configDocument,
        TomlTypeInfo<ConfigPaths>? configPaths,
        TomlTypeInfo<string>? stringTypeInfo,
        TomlTypeInfo<string[]>? stringArray) : base(options: options)
    {
        _ConfigDocument = configDocument;
        _ConfigPaths = configPaths;
        _String = stringTypeInfo;
        _StringArray = stringArray;
    }
}
