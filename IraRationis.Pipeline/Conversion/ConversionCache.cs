// /*
//  * @file ConversionCache.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Pipeline\Conversion\ConversionCache.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using IraRationis.Core.Assets;

namespace IraRationis.Pipeline.Conversion;

public sealed class ConversionCache
{
    private static long _sequence;

    private readonly string _root;

    public ConversionCache(
        string root)
    {
        _root = AssetPolicy.EnsureOutsideRepository(path: root);

        Directory.CreateDirectory(path: _root);
    }

    public string PathFor(
        CacheKey key)
    {
        return Path.Combine(
            path1: _root,
            path2: key.Hex[..2],
            path3: key.Hex[2..]);
    }

    public string GetOrConvert(
        IConverter converter,
        ReadOnlySpan<byte> input)
    {
        var key = CacheKey.Create(
            converter: converter,
            input: input);

        var path = PathFor(key: key);

        if (File.Exists(path: path))
        {
            return path;
        }

        var output = converter.Convert(input: input);
        var directory = Path.GetDirectoryName(path: path)!;

        AssetPolicy.EnsureOutsideRepository(path: directory);

        Directory.CreateDirectory(path: directory);

        var sequence = Interlocked.Increment(location: ref _sequence);

        var temporary = Path.Combine(
            path1: directory,
            path2: $".tmp-{Environment.ProcessId}-{sequence}-{Guid.NewGuid():N}");

        try
        {
            using (var stream = new FileStream(
                       path: temporary,
                       mode: FileMode.CreateNew,
                       access: FileAccess.Write,
                       share: FileShare.None))
            {
                stream.Write(buffer: output);

                stream.Flush(flushToDisk: true);
            }

            try
            {
                File.Move(
                    sourceFileName: temporary,
                    destFileName: path);
            }
            catch (IOException) when (File.Exists(path: path))
            {
                // Another publisher won the race. Its key identifies the same input.
            }

            return path;
        }
        finally
        {
            File.Delete(path: temporary);
        }
    }
}
