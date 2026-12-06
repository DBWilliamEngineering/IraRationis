// /*
//  * @file MediaFoundationDecoderVideoLayout.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Media\Decoding\Models\MediaFoundationDecoderVideoLayout.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

namespace IraRationis.Media.Decoding.Models;

internal readonly record struct MediaFoundationDecoderVideoLayout(
    int CodedWidth,
    int CodedHeight,
    int X,
    int Y,
    int Width,
    int Height)
{
    public int CodedBytes
    {
        get
        {
            return checked(CodedWidth * CodedHeight * 3 / 2);
        }
    }

    public int VisibleBytes
    {
        get
        {
            return checked(Width * Height * 3 / 2);
        }
    }

    public bool IsFullFrame
    {
        get
        {
            return X == 0 && Y == 0 && Width == CodedWidth && Height == CodedHeight;
        }
    }
}
