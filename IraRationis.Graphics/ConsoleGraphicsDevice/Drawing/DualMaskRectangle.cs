// /*
//  * @file DualMaskRectangle.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Drawing\DualMaskRectangle.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

using IraRationis.Graphics.Commands;
using IraRationis.Graphics.Descriptors.Models;
using IraRationis.Graphics.Drawing.Models;
using IraRationis.Graphics.Resources.Models;
using IraRationis.Graphics.Textures.Models;
using TerraFX.Interop.DirectX;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private const int DualMaskConstantsOffset = 64;

    private const int DualMaskConstantBytes = 64;

    private static bool TryBindDualMaskTextures(
        RecordedCommandState state,
        ulong table,
        nint target,
        out DualMaskRectangleBindings? bindings)
    {
        bindings = null;

        if (table > (ulong)nint.MaxValue - DualMaskConstantsOffset - (ulong)sizeof(ConstantDescriptor)
            || !TryReadConstantDescriptor(
                address: table + DualMaskConstantsOffset,
                minimum: DualMaskConstantBytes,
                descriptor: out var _)
            || !TryGetTextureSource(
                state: state,
                handle: table,
                source: out var first)
            || first == null
            || !IsDualMaskTexture(source: first)
            || !TryGetTextureSource(
                state: state,
                handle: table + 32,
                source: out var second)
            || second == null
            || !IsDualMaskTexture(source: second))
        {
            return RejectRectangleDraw(reason: "dual-mask rectangle requires two BC3 Texture2D views and a pixel CBV");
        }

        state.RetainObject(value: first.Resource);
        state.RetainObject(value: second.Resource);

        if (MaterializeHostResource(
                value: first.Resource,
                host: out var firstHost)
            < 0
            || firstHost == 0
            || MaterializeHostResource(
                value: second.Resource,
                host: out var secondHost)
            < 0
            || secondHost == 0
            || firstHost == target
            || secondHost == target)
        {
            return RejectRectangleDraw(reason: "dual-mask rectangle cannot materialize non-aliasing sample sources");
        }

        var description = new DescriptorHeapDescription { Kind = 0, Count = 2, Flags = 1 };
        var id = DescriptorHeapId;
        nint heap = 0;

        try
        {
            var result = ((delegate* unmanaged[Stdcall]<nint, DescriptorHeapDescription*, Guid*, nint*, int>)
                Slot(
                    value: (nint)_host,
                    index: 14))(
                (nint)_host,
                &description,
                &id,
                &heap);

            if (result < 0 || heap == 0)
            {
                return RejectRectangleDraw(reason: $"dual-mask descriptor heap HRESULT=0x{result:X8}");
            }

            var cpu = ((ID3D12DescriptorHeap*)heap)->GetCPUDescriptorHandleForHeapStart();
            var gpu = ((ID3D12DescriptorHeap*)heap)->GetGPUDescriptorHandleForHeapStart();

            var increment =
                _host->GetDescriptorHandleIncrementSize(
                    DescriptorHeapType: D3D12_DESCRIPTOR_HEAP_TYPE
                        .D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV);

            if (cpu.ptr == 0 || gpu.ptr == 0 || increment == 0)
            {
                return RejectRectangleDraw(reason: "dual-mask descriptor heap addresses unavailable");
            }

            WriteHostTextureShaderView(
                source: first,
                host: firstHost,
                handle: cpu);

            cpu.ptr += increment;

            WriteHostTextureShaderView(
                source: second,
                host: secondHost,
                handle: cpu);

            bindings = new DualMaskRectangleBindings(
                First: first,
                FirstHost: firstHost,
                Second: second,
                SecondHost: secondHost,
                Heap: heap,
                GpuTable: gpu.ptr);

            state.HostViews.Add(item: heap);
            heap = 0;

            return true;
        }
        finally
        {
            if (heap != 0)
            {
                _ = HostRelease(value: heap);
            }
        }
    }

    private static bool IsDualMaskTexture(
        TextureSource source)
    {
        if (!TryGetTextureView(
                source: source,
                viewFormat: out var format)
            || (DXGI_FORMAT)format is not (DXGI_FORMAT.DXGI_FORMAT_BC3_UNORM or DXGI_FORMAT.DXGI_FORMAT_BC3_UNORM_SRGB)
            || !SupportsHostTextureSampling(format: format))
        {
            return false;
        }

        // The guest sampler's degamma flag is immaterial for alpha or constant channels.
        return source.Description is not { } descriptor
            || ((ReadDescriptorUInt32(
                        bytes: descriptor,
                        offset: 8)
                    >> 9)
                & 7U)
            >= 3;
    }

    private static void TransitionDualMaskTextures(
        nint list,
        DualMaskRectangleBindings bindings,
        uint before,
        uint after)
    {
        TransitionHostResource(
            list: list,
            resource: bindings.FirstHost,
            before: before,
            after: after);

        if (bindings.SecondHost != bindings.FirstHost)
        {
            TransitionHostResource(
                list: list,
                resource: bindings.SecondHost,
                before: before,
                after: after);
        }
    }

    private static void PrepareDualMaskTextures(
        nint queue,
        DualMaskRectangleBindings bindings,
        OrderedTextureUploads? ordered)
    {
        if (!IsDualMaskSourceCurrent(
                source: bindings.First,
                host: bindings.FirstHost)
            || !IsDualMaskSourceCurrent(
                source: bindings.Second,
                host: bindings.SecondHost))
        {
            Environment.FailFast(message: "[graphics] Dual-mask texture view changed before submission.");
        }

        var firstWriter = GetResourceWriterQueue(resource: bindings.First.Resource);
        var secondWriter = GetResourceWriterQueue(resource: bindings.Second.Resource);

        if ((firstWriter != 0 && firstWriter != queue) || (secondWriter != 0 && secondWriter != queue))
        {
            Environment.FailFast(message: "[graphics] Dual-mask textures have an unverified cross-queue writer.");
        }

        if ((firstWriter == 0
                && !UploadTextureTexture(
                    queue: queue,
                    guest: bindings.First.Resource,
                    host: bindings.FirstHost,
                    failure: out var _,
                    ordered: ordered))
            || (bindings.SecondHost != bindings.FirstHost
                && secondWriter == 0
                && !UploadTextureTexture(
                    queue: queue,
                    guest: bindings.Second.Resource,
                    host: bindings.SecondHost,
                    failure: out var _,
                    ordered: ordered)))
        {
            Environment.FailFast(
                message: "[graphics] Dual-mask texture upload refused; inspect layout and source diagnostics.");
        }

        if (!IsDualMaskSourceCurrent(
                source: bindings.First,
                host: bindings.FirstHost)
            || !IsDualMaskSourceCurrent(
                source: bindings.Second,
                host: bindings.SecondHost))
        {
            Environment.FailFast(message: "[graphics] Dual-mask texture view changed during preparation.");
        }
    }

    private static bool IsDualMaskSourceCurrent(
        TextureSource source,
        nint host)
    {
        return IsTextureSourceCurrent(source: source) && ((ResourceObject*)source.Resource)->HostResource == host;
    }
}
