// /*
//  * @file CacheKey.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Pipeline\Conversion\CacheKey.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.Buffers.Binary;
using System.Text;
using Blake3;

namespace IraRationis.Pipeline.Conversion;

public sealed record CacheKey
{
    private CacheKey(
        string hex)
    {
        Hex = hex;
    }

    public string Hex
    {
        get;
    }

    public static CacheKey Create(
        IConverter converter,
        ReadOnlySpan<byte> input)
    {
        ArgumentNullException.ThrowIfNull(argument: converter);

        using var hasher = Hasher.New();

        hasher.Update(data: Encoding.UTF8.GetBytes(s: converter.Id));
        hasher.Update(data: new byte[1]);

        Span<byte> version = stackalloc byte[4];

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: version,
            value: converter.Version);

        hasher.Update(data: version);
        hasher.Update(data: input);

        var hash = hasher.Finalize();

        return new CacheKey(hex: hash.ToString());
    }
}
