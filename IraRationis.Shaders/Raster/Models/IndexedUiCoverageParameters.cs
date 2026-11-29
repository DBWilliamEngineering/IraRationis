/*
 * @file IndexedUiCoverageParameters.cs
 * @description Interprets the batched indexed UI pixel parameters used for coverage.
 * @author Damon William
 * @date 2026-11-29
 */

using System.Buffers.Binary;

namespace IraRationis.Shaders.Raster.Models;

public readonly record struct IndexedUiCoverageParameters(float Threshold, float Opacity, float SelectionId)
{
    public const int BufferBytes = 8 * sizeof(float);
    public const float IdentityOpacity = 1.0f;
    public const float PackedIdCount = 65_536.0f;
    public const float UnsignedConversionLimit = 4_294_967_296.0f;

    public bool RequiresTextures
    {
        get
        {
            return Opacity != IdentityOpacity &&
                   !(SelectionId >= PackedIdCount && SelectionId < UnsignedConversionLimit);
        }
    }

    public static IndexedUiCoverageParameters Read(ReadOnlySpan<byte> constants)
    {
        return new IndexedUiCoverageParameters(BinaryPrimitives.ReadSingleLittleEndian(constants),
            BinaryPrimitives.ReadSingleLittleEndian(constants[sizeof(float)..]),
            BinaryPrimitives.ReadSingleLittleEndian(constants[(2 * sizeof(float))..]));
    }
}
