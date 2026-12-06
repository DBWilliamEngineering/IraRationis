// /*
//  * @file HostTextureViewFormatTests.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Runtime.Tests\Contracts\HostTextureViewFormatTests.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.Buffers.Binary;
using IraRationis.Graphics.Resources;
using IraRationis.Graphics.Resources.Models;

namespace IraRationis.Runtime.Tests.Contracts;

internal static class HostTextureViewFormatTests
{
    internal static void Run()
    {
        var captured = new ResourceDescription
        {
            Dimension = 3, Width = 3840, Height = 2160, DepthOrArraySize = 1,
            MipLevels = 1, Format = 29, SampleCount = 1, Flags = 0xC00001
        };

        var linear = View(format: 28);
        var srgb = View(format: 29);

        Require(
            condition: HostTextureViewFormats.BackingFormat(guest: captured) == 27
            && captured.Format == 29
            && HostTextureViewFormats.RequiresExplicitDefaultView(guest: captured),
            description: "captured sRGB target uses typeless host storage");

        Require(
            condition: HostTextureViewFormats.TryResolveTargetView(
                guest: captured,
                depth: false,
                descriptor: linear,
                viewFormat: out var linearFormat)
            && linearFormat == 28,
            description: "captured linear RTV is accepted");

        Require(
            condition: HostTextureViewFormats.TryResolveTargetView(
                guest: captured,
                depth: false,
                descriptor: srgb,
                viewFormat: out var srgbFormat)
            && srgbFormat == 29,
            description: "explicit sRGB RTV is preserved");

        Require(
            condition: HostTextureViewFormats.TryResolveTargetView(
                guest: captured,
                depth: false,
                descriptor: null,
                viewFormat: out var defaultFormat)
            && defaultFormat == 29,
            description: "default guest RTV remains sRGB");

        Require(
            condition: !HostTextureViewFormats.TryResolveTargetView(
                guest: captured,
                depth: false,
                descriptor: View(format: 87),
                viewFormat: out var _),
            description: "unrelated family rejected");

        Require(
            condition: !HostTextureViewFormats.TryResolveTargetView(
                guest: captured,
                depth: false,
                descriptor: View(format: 27),
                viewFormat: out var _),
            description: "typeless RTV rejected");

        Require(
            condition: !HostTextureViewFormats.TryResolveTargetView(
                guest: captured,
                depth: false,
                descriptor: View(
                    format: 28,
                    dimension: 5),
                viewFormat: out var _),
            description: "array RTV rejected");

        Require(
            condition: !HostTextureViewFormats.TryResolveTargetView(
                guest: captured,
                depth: false,
                descriptor: View(
                    format: 28,
                    dimension: 4,
                    mip: 1),
                viewFormat: out var _),
            description: "nonzero mip rejected");

        Require(
            condition: !HostTextureViewFormats.TryResolveTargetView(
                guest: captured,
                depth: false,
                descriptor: View(
                    format: 28,
                    dimension: 4,
                    mip: 0,
                    plane: 1),
                viewFormat: out var _),
            description: "nonzero plane rejected");

        Require(
            condition: !HostTextureViewFormats.TryResolveTargetView(
                guest: captured,
                depth: false,
                descriptor: linear[..20],
                viewFormat: out var _),
            description: "truncated RTV rejected");

        Require(
            condition: !HostTextureViewFormats.TryResolveTargetView(
                guest: captured,
                depth: true,
                descriptor: linear,
                viewFormat: out var _),
            description: "color target is not a DSV");

        VerifyExpandedRenderTargetClear(texture: captured);
        VerifyIntegerRenderTargetClear(texture: captured);

        var typed = captured;
        typed.Format = 28;

        Require(
            condition: HostTextureViewFormats.BackingFormat(guest: typed) == 28
            && !HostTextureViewFormats.RequiresExplicitDefaultView(guest: typed)
            && HostTextureViewFormats.TryResolveTargetView(
                guest: typed,
                depth: false,
                descriptor: linear,
                viewFormat: out var _),
            description: "ordinary UNORM path unchanged");

        Require(
            condition: !HostTextureViewFormats.TryResolveTargetView(
                guest: typed,
                depth: false,
                descriptor: srgb,
                viewFormat: out var _),
            description: "unpromoted typed cross-cast rejected");

        var typeless = captured;
        typeless.Format = 27;

        Require(
            condition: HostTextureViewFormats.TryResolveTargetView(
                guest: typeless,
                depth: false,
                descriptor: linear,
                viewFormat: out var _)
            && HostTextureViewFormats.TryResolveTargetView(
                guest: typeless,
                depth: false,
                descriptor: srgb,
                viewFormat: out var _)
            && !HostTextureViewFormats.TryResolveTargetView(
                guest: typeless,
                depth: false,
                descriptor: null,
                viewFormat: out var _),
            description: "existing typeless path preserved");

        var sampled = captured;
        sampled.Flags = 0;

        Require(
            condition: HostTextureViewFormats.BackingFormat(guest: sampled) == 29
            && !HostTextureViewFormats.RequiresExplicitDefaultView(guest: sampled)
            && !HostTextureViewFormats.IsCompatible(
                guest: sampled,
                viewFormat: 28),
            description: "ordinary sRGB sampled texture unchanged");

        var unsupported = captured;
        unsupported.MipLevels = 2;

        Require(
            condition: HostTextureViewFormats.BackingFormat(guest: unsupported) == 27
            && HostTextureViewFormats.IsSampledCompatible(
                guest: unsupported,
                format: 28)
            && !HostTextureViewFormats.TryResolveTargetView(
                guest: unsupported,
                depth: false,
                descriptor: linear,
                viewFormat: out var _),
            description: "multi-mip backing generalized without broadening legacy draw binding");

        unsupported = captured;
        unsupported.SampleCount = 4;

        Require(
            condition: HostTextureViewFormats.BackingFormat(guest: unsupported) == 29,
            description: "MSAA cast not broadened");

        unsupported = captured;
        unsupported.DepthOrArraySize = 2;

        Require(
            condition: HostTextureViewFormats.BackingFormat(guest: unsupported) == 29,
            description: "array cast not broadened");

        unsupported = captured;
        unsupported.Flags |= 4;

        Require(
            condition: HostTextureViewFormats.BackingFormat(guest: unsupported) == 27
            && HostTextureViewFormats.TryResolveTargetView(
                guest: unsupported,
                depth: false,
                descriptor: linear,
                viewFormat: out var _),
            description: "linear RTV/UAV storage family generalized");

        unsupported.MipLevels = 12;

        Require(
            condition: HostTextureViewFormats.BackingFormat(guest: unsupported) == 27
            && HostTextureViewFormats.IsSampledCompatible(
                guest: unsupported,
                format: 28)
            && HostTextureViewFormats.IsSampledCompatible(
                guest: unsupported,
                format: 29),
            description: "mipped RT/UAV preserves linear and sRGB views");

        unsupported.Flags |= 2;

        Require(
            condition: HostTextureViewFormats.BackingFormat(guest: unsupported) == 29,
            description: "depth flag rejected");

        sampled.Format = 65;

        Require(
            condition: HostTextureViewFormats.IsSampledCompatible(
                guest: sampled,
                format: 65)
            && HostTextureViewFormats.TryGetColorCopyFormat(
                storage: 65,
                format: out var alphaCopy)
            && alphaCopy == 65,
            description: "A8 alpha mask");

        sampled.Format = 60;

        Require(
            condition: HostTextureViewFormats.IsSampledCompatible(
                guest: sampled,
                format: 61)
            && HostTextureViewFormats.TryGetColorCopyFormat(
                storage: 60,
                format: out var redCopy)
            && redCopy == 61
            && !HostTextureViewFormats.IsSampledCompatible(
                guest: sampled,
                format: 65)
            && !HostTextureViewFormats.IsSampledCompatible(
                guest: sampled,
                format: 62),
            description: "typeless R8 with explicit normalized view only");

        sampled.Format = 92;

        Require(
            condition: HostTextureViewFormats.IsSampledCompatible(
                guest: sampled,
                format: 93)
            && HostTextureViewFormats.TryGetColorCopyFormat(
                storage: 92,
                format: out var xCopy)
            && xCopy == 88,
            description: "BGRX storage family");

        Require(
            condition: !HostTextureViewFormats.TryGetColorCopyFormat(
                storage: 20,
                format: out var _)
            && !HostTextureViewFormats.TryGetColorCopyFormat(
                storage: 42,
                format: out var _)
            && HostTextureViewFormats.IsComponentMapping(mapping: 5768)
            && !HostTextureViewFormats.IsComponentMapping(mapping: 0)
            && !HostTextureViewFormats.IsComponentMapping(mapping: 0x1FFF),
            description: "reject depth, integer and malformed mappings");

        Console.WriteLine(value: "Host RGBA8 backing and typed view contracts passed (CPU only).");
        Console.WriteLine(value: "R77 sampled alpha and typeless color storage contracts passed (CPU only).");
    }

    private static void VerifyIntegerRenderTargetClear(
        ResourceDescription texture)
    {
        foreach (var format in new uint[] { 3, 17, 42, 62 })
        {
            texture.Format = format;

            Require(
                condition: HostTextureViewFormats.TryResolveRenderTargetClear(
                    guest: texture,
                    descriptor: View(format: format),
                    format: out var resolved,
                    view: out var view)
                && resolved == format
                && view.CoversAllSubresources(texture: texture),
                description: "typed integer zero-clear view admitted");

            Require(
                condition: !HostTextureViewFormats.TryResolveTargetView(
                    guest: texture,
                    depth: false,
                    descriptor: View(format: format),
                    viewFormat: out var _)
                && !HostTextureViewFormats.IsSampledColorFormat(format: format),
                description: "integer clear does not broaden sampling/draw");
        }

        Require(
            condition: HostTextureViewFormats.IsUnambiguousIntegerClear(values: [0f, 0f, 0f, 0f])
            && !HostTextureViewFormats.IsUnambiguousIntegerClear(values: [0f, 0f, 0f, 1f])
            && !HostTextureViewFormats.IsUnambiguousIntegerClear(values: [0f, 0f, 0f, float.NaN])
            && !HostTextureViewFormats.IsUnambiguousIntegerClear(
                values: [0f, 0f, 0f, BitConverter.UInt32BitsToSingle(value: 0x80000000)]),
            description: "integer clear only admits bit-exact positive zero");
    }

    private static void VerifyExpandedRenderTargetClear(
        ResourceDescription texture)
    {
        const uint textureArrayDimension = 5;
        texture.Format = HostTextureViewFormats.Rgba8Unorm;
        texture.MipLevels = 2;
        texture.DepthOrArraySize = 3;

        var descriptor = View(
            format: texture.Format,
            dimension: textureArrayDimension,
            mip: 1,
            plane: 1);

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: descriptor.AsSpan(start: 16),
            value: 2);

        Require(
            condition: HostTextureViewFormats.TryResolveRenderTargetClear(
                guest: texture,
                descriptor: descriptor,
                format: out var format,
                view: out var view)
            && format == texture.Format
            && view.Mip == 1
            && view.FirstSlice == 1
            && view.SliceCount == 2
            && !view.CoversAllSubresources(texture: texture),
            description: "color clear keeps the exact array and mip selection");

        Require(
            condition: !HostTextureViewFormats.TryResolveTargetView(
                guest: texture,
                depth: false,
                descriptor: descriptor,
                viewFormat: out var _),
            description: "expanded color clear view is refused by draw binding");

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: descriptor.AsSpan(start: 20),
            value: 1);

        Require(
            condition: !HostTextureViewFormats.TryResolveRenderTargetClear(
                guest: texture,
                descriptor: descriptor,
                format: out var _,
                view: out var _),
            description: "array RTV color clear rejects a nonzero plane");

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: descriptor.AsSpan(start: 20),
            value: 0);

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: descriptor.AsSpan(start: 16),
            value: 3);

        Require(
            condition: !HostTextureViewFormats.TryResolveRenderTargetClear(
                guest: texture,
                descriptor: descriptor,
                format: out var _,
                view: out var _),
            description: "array RTV color clear rejects slices beyond the resource");

        Require(
            condition: HostTextureViewFormats.TryResolveRenderTargetClear(
                guest: texture,
                descriptor: null,
                format: out var _,
                view: out var baseMip)
            && !baseMip.CoversAllSubresources(texture: texture),
            description: "implicit RTV clears only the base mip");

        texture.MipLevels = 1;

        Require(
            condition: HostTextureViewFormats.TryResolveRenderTargetClear(
                guest: texture,
                descriptor: null,
                format: out var _,
                view: out var wholeArray)
            && wholeArray.CoversAllSubresources(texture: texture),
            description: "implicit RTV covers every slice in a single-mip array");

        texture.Format = HostTextureViewFormats.Rgba8Typeless;

        Require(
            condition: !HostTextureViewFormats.TryResolveRenderTargetClear(
                guest: texture,
                descriptor: null,
                format: out var _,
                view: out var _),
            description: "typeless base storage requires an explicit typed RTV");
    }

    private static byte[] View(
        uint format,
        uint dimension = 4,
        uint mip = 0,
        uint plane = 0)
    {
        var bytes = new byte[24];

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: bytes,
            value: format);

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: bytes.AsSpan(start: 4),
            value: dimension);

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: bytes.AsSpan(start: 8),
            value: mip);

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: bytes.AsSpan(start: 12),
            value: plane);

        return bytes;
    }

    private static void Require(
        bool condition,
        string description)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message: $"Host texture view contract failed: {description}.");
        }
    }
}
