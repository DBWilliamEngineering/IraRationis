// /*
//  * @file TitleImages.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Loader\Images\TitleImages.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using IraRationis.Loader.Imports;
using IraRationis.Loader.Imports.Models;
using IraRationis.PE.Models;
using IraRationis.PE.Parsing;

namespace IraRationis.Loader.Images;

public sealed class TitleImages(
    string titleDirectory,
    string cacheDirectory,
    Func<string, bool> wanted,
    IImportResolver inner) : IImportResolver
{
    private readonly Dictionary<string, LoadedImage> _images = new(comparer: StringComparer.OrdinalIgnoreCase);

    private readonly List<LoadedImage> _ordered = [];

    public IReadOnlyList<LoadedImage> Ordered
    {
        get
        {
            return _ordered;
        }
    }

    public ImportResolution? Resolve(
        string dll,
        ImportSymbol symbol)
    {
        var result = inner.Resolve(
            dll: dll,
            symbol: symbol);

        if (result.HasValue)
        {
            return result;
        }

        if (_images.TryGetValue(
                key: dll,
                value: out var image)
            && image.Export(symbol: symbol) is { } address)
        {
            return new ImportResolution(
                Address: address,
                Provenance: ImportProvenance.Title);
        }

        return null;
    }

    public void MapDependencies(
        PeImage info)
    {
        foreach (var module in info.Imports.Concat(second: info.DelayImports))
        {
            var name = module.Dll;

            if (name.Length == 0
                || name.Contains(value: '/')
                || name.Contains(value: '\\')
                || name.Contains(value: ':')
                || name.Contains(value: '\0')
                || !wanted(arg: name)
                || _images.ContainsKey(key: name))
            {
                continue;
            }

            var path = Path.Combine(
                path1: titleDirectory,
                path2: name);

            if (!File.Exists(path: path))
            {
                continue;
            }

            var prepared = ImagePreparation.Prepare(original: File.ReadAllBytes(path: path));

            if (!prepared.Info.IsDll)
            {
                throw new InvalidDataException(message: $"Expected a DLL: {path}");
            }

            var image = LoadedImage.Load(
                prepared: prepared,
                directory: cacheDirectory);

            _images.Add(
                key: name,
                value: image);

            MapDependencies(info: image.Info);

            _ordered.Add(item: image);
        }
    }

    public string GetOriginalPath(
        LoadedImage image)
    {
        foreach ((var name, var value) in _images)
        {
            if (ReferenceEquals(
                    objA: value,
                    objB: image))
            {
                return Path.Combine(
                    path1: titleDirectory,
                    path2: name);
            }
        }

        throw new ArgumentException(
            message: "Unknown title image.",
            paramName: nameof(image));
    }
}
