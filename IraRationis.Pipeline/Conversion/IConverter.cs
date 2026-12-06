// /*
//  * @file IConverter.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Pipeline\Conversion\IConverter.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

namespace IraRationis.Pipeline.Conversion;

public interface IConverter
{
    string Id
    {
        get;
    }

    uint Version
    {
        get;
    }

    byte[] Convert(
        ReadOnlySpan<byte> input);
}
