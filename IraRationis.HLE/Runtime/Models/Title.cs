// /*
//  * @file Title.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.HLE\Runtime\Models\Title.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.Globalization;
using System.Xml;
using System.Xml.Linq;

namespace IraRationis.HLE.Runtime.Models;

public sealed record Title(
    uint Id,
    string StoreId,
    string Storage,
    ulong StorageBytes)
{
    public static Title Empty
    {
        get;
    } = new(
        Id: 0,
        StoreId: string.Empty,
        Storage: string.Empty,
        StorageBytes: 0);

    public static Title FromManifest(
        string text)
    {
        if (string.IsNullOrWhiteSpace(value: text))
        {
            return Empty;
        }

        // The original uses a small tolerant XML scanner. Use the standard XML reader for
        // valid manifests, prohibit DTDs and retain zero/empty defaults for invalid input.
        try
        {
            using var input = new StringReader(s: text.TrimStart(trimChar: '\uFEFF'));

            using var reader = XmlReader.Create(
                input: input,
                settings: new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });

            var root = XDocument.Load(reader: reader)
                .Root;

            if (root is null || root.Name != "Game")
            {
                return Empty;
            }

            var idText = root
                .Element(name: "TitleId")
                ?.Value.Trim();

            var sizeText = root
                .Element(name: "PersistentLocalStorage")
                ?.Element(name: "SizeMB")
                ?.Value.Trim();

            _ = uint.TryParse(
                s: idText,
                style: NumberStyles.AllowHexSpecifier,
                provider: CultureInfo.InvariantCulture,
                result: out var id);

            _ = ulong.TryParse(
                s: sizeText,
                style: NumberStyles.None,
                provider: CultureInfo.InvariantCulture,
                result: out var sizeMb);

            return new Title(
                Id: id,
                StoreId: root
                    .Element(name: "StoreId")
                    ?.Value.Trim()
                ?? string.Empty,
                Storage: string.Empty,
                StorageBytes: sizeMb << 20);
        }
        catch (XmlException)
        {
            return Empty;
        }
    }

    public string GetSavesPath()
    {
        return Path.Combine(
            path1: Path.GetDirectoryName(path: Storage) ?? string.Empty,
            path2: "saves");
    }
}
