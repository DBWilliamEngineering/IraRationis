// /*
//  * @file PlanarColorSources.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Textures\PlanarColor\PlanarColorSources.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using IraRationis.Graphics.Commands;
using IraRationis.Graphics.Resources.Models;
using IraRationis.Graphics.Textures.Models;
using TerraFX.Interop.DirectX;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private const int PlanarColorVertexOffset = 768;

    private const int PlanarColorSharedConstantBytes = 132;

    private const int PlanarColorLookupEnableOffset = 0x70;

    private static long _planarColorRefusalObservations;

    private static bool RejectPlanarColorDraw(
        string reason)
    {
        if (ShouldReportGraphicsRefusal(
                counter: ref _planarColorRefusalObservations,
                count: out var count))
        {
            Console.Error.WriteLine(value: $"[graphics] planar-color draw REFUSED: {reason}; observations={count}.");
        }

        return false;
    }

    private static bool TryGetPlanarColorSources(
        RecordedCommandState state,
        ulong table,
        bool srgbTexture,
        out TextureSource? transform,
        out PlanarColorTextureBinding[] textures)
    {
        textures = [];

        if (!TryGetTextureSource(
                state: state,
                handle: table,
                source: out transform)
            || transform == null
            || !TryGetTextureBuffer(
                source: transform,
                address: out var _))
        {
            return RejectPlanarColorDraw(reason: "table+0 requires a live transform buffer SRV");
        }

        state.RetainObject(value: transform.Resource);

        if (srgbTexture)
        {
            if (!TryGetTextureSource(
                    state: state,
                    handle: table + 0x20,
                    source: out var texture)
                || texture == null
                || !TryGetTextureView(
                    source: texture,
                    viewFormat: out var _)
                || !TryReadConstantDescriptor(
                    address: table + 0x40,
                    minimum: TextureSecondTransformOffset + TextureTransformBytes,
                    descriptor: out var _))
            {
                return RejectPlanarColorDraw(
                    reason: "sRGB texture-strip requires Texture2D at table+0x20 and transform CBV at table+0x40");
            }

            state.RetainObject(value: texture.Resource);

            if (MaterializeHostResource(
                    value: texture.Resource,
                    host: out var host)
                < 0
                || host == 0)
            {
                return RejectPlanarColorDraw(reason: "cannot materialize sRGB texture-strip Texture2D");
            }

            textures =
            [
                new PlanarColorTextureBinding(
                    Source: texture,
                    Host: host)
            ];

            return true;
        }

        var bindings = new List<PlanarColorTextureBinding>(capacity: 4);

        for (var planeIndex = 0; planeIndex < 3; planeIndex++)
        {
            var handle = table + (uint)(planeIndex + 1) * 32;

            if (!TryGetTextureSource(
                    state: state,
                    handle: handle,
                    source: out var source)
                || source == null
                || !TryGetTextureView(
                    source: source,
                    viewFormat: out var _))
            {
                return RejectPlanarColorDraw(
                    reason: $"table+0x{(planeIndex + 1) * 32:X} requires a supported Texture2D plane");
            }

            state.RetainObject(value: source.Resource);

            if (MaterializeHostResource(
                    value: source.Resource,
                    host: out var host)
                < 0
                || host == 0)
            {
                return RejectPlanarColorDraw(reason: $"cannot materialize Texture2D plane {planeIndex}");
            }

            bindings.Add(
                item: new PlanarColorTextureBinding(
                    Source: source,
                    Host: host));
        }

        if (TryGetTextureSource(
                state: state,
                handle: table + 0x80,
                source: out var lookup)
            && lookup != null
            && IsPlanarColorLookupView(source: lookup))
        {
            state.RetainObject(value: lookup.Resource);

            if (MaterializeHostResource(
                    value: lookup.Resource,
                    host: out var host)
                < 0
                || host == 0)
            {
                return RejectPlanarColorDraw(reason: "cannot materialize the optional Texture3D color lookup");
            }

            bindings.Add(
                item: new PlanarColorTextureBinding(
                    Source: lookup,
                    Host: host));
        }

        textures = bindings.ToArray();

        return true;
    }

    private static bool IsPlanarColorLookupView(
        TextureSource source)
    {
        var description = ((ResourceObject*)source.Resource)->Description;

        if (description.Dimension != 4
            || description.MipLevels != 1
            || description.SampleCount != 1
            || description.Width is < 33 or > 40
            || description.Height is < 33 or > 40
            || description.DepthOrArraySize != 33
            || (description.Flags & 8U) != 0
            || description.Format is not (2 or 10 or 11 or 24 or 28))
        {
            return false;
        }

        if (source.Description is not { } bytes)
        {
            return true;
        }

        return bytes.Length == 40
            && ReadDescriptorUInt32(
                bytes: bytes,
                offset: 0)
            == description.Format
            && ReadDescriptorUInt32(
                bytes: bytes,
                offset: 4)
            == 8
            && ReadDescriptorUInt32(
                bytes: bytes,
                offset: 16)
            == 0
            && ReadDescriptorUInt32(
                bytes: bytes,
                offset: 20) is 1 or uint.MaxValue
            && ReadDescriptorUInt32(
                bytes: bytes,
                offset: 24)
            == 0;
    }

    private static void WritePlanarColorViews(
        nint heap,
        PlanarColorTextureBinding[] textures,
        bool srgbTexture)
    {
        var handle = ((ID3D12DescriptorHeap*)heap)->GetCPUDescriptorHandleForHeapStart();
        var increment = _host->GetDescriptorHandleIncrementSize(DescriptorHeapType: 0);

        for (var textureIndex = 0; textureIndex < 4; textureIndex++)
        {
            if (textureIndex < textures.Length)
            {
                var binding = textures[textureIndex];

                WriteHostTextureShaderView(
                    source: binding.Source,
                    host: binding.Host,
                    handle: handle);
            }
            else
            {
                var emptyLookup = new D3D12_SHADER_RESOURCE_VIEW_DESC
                {
                    Format = (DXGI_FORMAT)28,
                    ViewDimension = (D3D12_SRV_DIMENSION)(srgbTexture
                        ? 4
                        : 8),
                    Shader4ComponentMapping = 5768
                };

                if (srgbTexture)
                {
                    emptyLookup.Anonymous.Texture2D.MipLevels = 1;
                }
                else
                {
                    emptyLookup.Anonymous.Texture3D.MipLevels = 1;
                }

                _host->CreateShaderResourceView(
                    pResource: null,
                    pDesc: &emptyLookup,
                    DestDescriptor: handle);
            }

            handle.ptr += increment;
        }
    }

    private static void TransitionPlanarColorTextures(
        nint list,
        PlanarColorTextureBinding[] textures,
        uint before,
        uint after)
    {
        for (var textureIndex = 0; textureIndex < textures.Length; textureIndex++)
        {
            if (!HasEarlierPlanarColorHost(
                    textures: textures,
                    textureIndex: textureIndex))
            {
                var binding = textures[textureIndex];

                TransitionHostResource(
                    list: list,
                    resource: binding.Host,
                    before: before,
                    after: after,
                    subresource: binding.DepthPlaneSubresource ?? uint.MaxValue);
            }
        }
    }

    private static bool HasEarlierPlanarColorHost(
        PlanarColorTextureBinding[] textures,
        int textureIndex)
    {
        // O(1): the verified root contract contains at most four texture bindings.
        for (var previousIndex = 0; previousIndex < textureIndex; previousIndex++)
        {
            if (textures[previousIndex].Host == textures[textureIndex].Host
                && textures[previousIndex].Source.Resource == textures[textureIndex].Source.Resource
                && textures[previousIndex].Source.Generation == textures[textureIndex].Source.Generation
                && textures[previousIndex].DepthPlaneSubresource == textures[textureIndex].DepthPlaneSubresource)
            {
                return true;
            }
        }

        return false;
    }
}
