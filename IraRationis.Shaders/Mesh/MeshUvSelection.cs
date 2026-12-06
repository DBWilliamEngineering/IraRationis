// /*
//  * @file MeshUvSelection.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Shaders\Mesh\MeshUvSelection.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

/*
 * @file MeshUvSelection.cs
 * @description Resolves the projected and material UV selectors for the verified decoration mesh program.
 * @author Damon William
 * @date 2026-11-29
 */

using System.Buffers.Binary;

namespace IraRationis.Shaders.Mesh;

public readonly record struct MeshUvSelection(
    uint MaterialSelector,
    uint ProjectedSelector)
{
    private const int MaterialSelectorOffset = 0x70;

    private const int ProjectedSelectorOffset = 0x74;

    private const uint LastSelector = 5;

    private const int FirstUvStream = 2;

    public bool MaterialUsesProjectedCoordinates
    {
        get
        {
            return MaterialSelector == ProjectedSelector;
        }
    }

    public int ProjectedStream
    {
        get
        {
            return FirstUvStream + (int)ProjectedSelector;
        }
    }

    // The material selector falls through to UV1 for selector 0.
    public int MaterialStream
    {
        get
        {
            return MaterialUsesProjectedCoordinates
                ? ProjectedStream
                : FirstUvStream
                + (int)Math.Max(
                    val1: 1U,
                    val2: MaterialSelector);
        }
    }

    public static bool TryRead(
        ReadOnlySpan<byte> constants,
        out MeshUvSelection selection)
    {
        selection = default(MeshUvSelection);

        if (constants.Length != MeshStencilProjection.ConstantBytes)
        {
            return false;
        }

        var material = BinaryPrimitives.ReadUInt32LittleEndian(source: constants[MaterialSelectorOffset..]);
        var projected = BinaryPrimitives.ReadUInt32LittleEndian(source: constants[ProjectedSelectorOffset..]);

        if (material > LastSelector || projected > LastSelector)
        {
            return false;
        }

        selection = new MeshUvSelection(
            MaterialSelector: material,
            ProjectedSelector: projected);

        return true;
    }
}
