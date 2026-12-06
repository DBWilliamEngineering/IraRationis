// /*
//  * @file IndexedUiCoverageParameters.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Shaders\Raster\Models\IndexedUiCoverageParameters.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

/*
 * @file IndexedUiCoverageParameters.cs
 * @description Interprets the batched indexed UI pixel parameters used for coverage.
 * @author Damon William
 * @date 2026-11-29
 */

using System.Buffers.Binary;

namespace IraRationis.Shaders.Raster.Models;

public readonly record struct IndexedUiCoverageParameters(
    float Threshold,
    float Opacity,
    float SelectionId)
{
    public const int BufferBytes = 8 * sizeof(float);

    public const float IdentityOpacity = 1.0f;

    public const float PackedIdCount = 65_536.0f;

    public const float UnsignedConversionLimit = 4_294_967_296.0f;

    public bool RequiresTextures
    {
        get
        {
            return Opacity != IdentityOpacity
                && !(SelectionId >= PackedIdCount && SelectionId < UnsignedConversionLimit);
        }
    }

    public static IndexedUiCoverageParameters Read(
        ReadOnlySpan<byte> constants)
    {
        return new IndexedUiCoverageParameters(
            Threshold: BinaryPrimitives.ReadSingleLittleEndian(source: constants),
            Opacity: BinaryPrimitives.ReadSingleLittleEndian(source: constants[sizeof(float)..]),
            SelectionId: BinaryPrimitives.ReadSingleLittleEndian(source: constants[(2 * sizeof(float))..]));
    }
}
