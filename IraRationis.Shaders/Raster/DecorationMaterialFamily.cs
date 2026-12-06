// /*
//  * @file DecorationMaterialFamily.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Shaders\Raster\DecorationMaterialFamily.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

/*
 * @file DecorationMaterialFamily.cs
 * @description Identifies verified native programs for the parameterized decoration renderer.
 * @author Damon William
 * @date 2026-12-02
 */

namespace IraRationis.Shaders.Raster;

public static class DecorationMaterialFamily
{
    public const int BoundTargetCount = 5;

    public const byte PrimaryOutput = 0x01;

    public const byte MaximumOutputMask = (1 << BoundTargetCount) - 1;

    // These identities protect admission. The live signature and PSO select the host layout.
    private static readonly string[] VerifiedShaderHashes =
    [
        "7701DF719F1FA351C6038DD6D467F46BAF4D5FCBE98F7484739BFEEDEAF8DA59",
        "CD0BFB80B232B13E08039EEC260798A8AADD99C927722D55542B3473B5CA3A4A",
        "EABE3F77918002BDB698FD1529F3D3D30C16334491A7C59656DD3FD521EFA1B4",
        "D6721E16B1A7932B47FF46C82BB15F7632F373B087B1D48C26D6F12889A37B29",
        "4887BCBB8C113CC1BDE762FEE92E91C1D26D7B44BC633786132C36CD7EBC2D4B",
        "63DBD9E796F39E3E7A62FCB45111E26603BA60BB2A86FBF9A64B00B58D30BFAA",
        "B018C43618D968E6CA28ADCBD1C0795BE7157D5786D0ED5EB148BC48C530599A",
        "5FB9D4AD5B86CFA0AA4FBDAB3F3F8A6F097D1D595D12A0E38FE3AD5C2B4D2E30",
        "CBC8BAA3A09CCA2AB19AA2342142EE3BAFBE4767B2C833300C913F613279E943",
        "D2F3898C989710813B173D55D8226E5946282797712E1A824CC830C7529C1633",
        "35C0787A9E28D9F95673294DCC94DFDCAC4E9CB2DE91C8355B0D3C86554C2EAC",
        "5699E5BA007B78B034B6A20ECBA02EAF8E35229F12EA5EC9C388553FC426691E",
        "987B9D7C8670F73C816BBE6916F70F979576516F1618376B5075EE237F5323ED",
        "DD23138BE92C06FE4DAE8609FE7BA91DE121241DB33069149F7746FB27D057C9",
        "413A90444D53122E9C48C07B510EEEB60F529DE49D71A2B20756CFC90E1349E1",
        "A9E8DC80FD41A80E5F8334AA11E8619E3EDEAB3629DB7895877F15FB4119DA43"
    ];

    public static bool MatchesVerifiedProgram(
        string hash,
        byte outputMask)
    {
        return (outputMask & PrimaryOutput) != 0
            && outputMask <= MaximumOutputMask
            && string.Equals(
                a: hash,
                b: VerifiedShaderHashes[outputMask >> 1],
                comparisonType: StringComparison.Ordinal);
    }
}
