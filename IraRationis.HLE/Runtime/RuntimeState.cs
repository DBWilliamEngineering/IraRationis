// /*
//  * @file RuntimeState.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.HLE\Runtime\RuntimeState.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using IraRationis.HLE.Runtime.Models;

namespace IraRationis.HLE.Runtime;

public static class RuntimeState
{
    private static readonly Lock StateLock = new();

    private static readonly Dictionary<nuint, string> ImagePaths = new();

    private static nint _mainImage;

    private static Func<string, nuint?>? _titleDllLoader;

    private static Title _title = Title.Empty;

    public static nuint? MainImage
    {
        get
        {
            var address = Volatile.Read(location: ref _mainImage);

            return address == 0
                ? null
                : (nuint)address;
        }
    }

    public static Title CurrentTitle
    {
        get
        {
            lock (StateLock)
            {
                return _title;
            }
        }

        set
        {
            lock (StateLock)
            {
                _title = value;
            }
        }
    }

    public static void SetMainImage(
        nuint address)
    {
        Volatile.Write(
            location: ref _mainImage,
            value: (nint)address);
    }

    public static void SetImagePath(
        nuint address,
        string path)
    {
        var absolute = Path.GetFullPath(path: path);

        lock (StateLock)
        {
            ImagePaths.Remove(key: address);

            ImagePaths.Add(
                key: address,
                value: absolute);
        }
    }

    public static void ForgetImage(
        nuint address)
    {
        lock (StateLock)
        {
            ImagePaths.Remove(key: address);
        }
    }

    public static string? GetImagePath(
        nuint address)
    {
        lock (StateLock)
        {
            return ImagePaths.GetValueOrDefault(key: address);
        }
    }

    public static nuint? FindImage(
        string file)
    {
        lock (StateLock)
        {
            foreach ((var address, var path) in ImagePaths)
            {
                if (string.Equals(
                        a: Path.GetFileName(path: path),
                        b: file,
                        comparisonType: StringComparison.OrdinalIgnoreCase))
                {
                    return address;
                }
            }
        }

        return null;
    }

    public static void SetTitleDllLoader(
        Func<string, nuint?> loader)
    {
        ArgumentNullException.ThrowIfNull(argument: loader);

        Interlocked.CompareExchange(
            location1: ref _titleDllLoader,
            value: loader,
            comparand: null);
    }

    public static nuint? LoadTitleDll(
        string file)
    {
        var loader = Volatile.Read(location: ref _titleDllLoader);

        return loader?.Invoke(arg: file);
    }
}
