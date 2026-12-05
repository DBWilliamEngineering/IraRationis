// SPDX-License-Identifier: GPL-3.0-or-later
// Independently authored bounded structured SRV prefix normalization.
using IraRationis.Graphics.Resources.Models;
using TerraFX.Interop.DirectX;

namespace IraRationis.Graphics.Resources;

internal static class StructuredShaderReadView
{
    internal static bool TryGetPrefix(in ResourceDescription resource, ulong address,
        in D3D12_SHADER_RESOURCE_VIEW_DESC view, uint stride, uint count, out GuestBufferRange prefix)
    {
        prefix = default;
        var buffer = view.Anonymous.Buffer;

        if (stride is 0 or > 2048 || stride % sizeof(uint) != 0 || count == 0 ||
            view.Format != DXGI_FORMAT.DXGI_FORMAT_UNKNOWN ||
            view.ViewDimension != D3D12_SRV_DIMENSION.D3D12_SRV_DIMENSION_BUFFER ||
            view.Shader4ComponentMapping != 5768 ||
            buffer.Flags != D3D12_BUFFER_SRV_FLAGS.D3D12_BUFFER_SRV_FLAG_NONE ||
            buffer.StructureByteStride != stride || count > buffer.NumElements ||
            resource.Dimension != (uint)D3D12_RESOURCE_DIMENSION.D3D12_RESOURCE_DIMENSION_BUFFER ||
            resource.Format != (uint)DXGI_FORMAT.DXGI_FORMAT_UNKNOWN ||
            resource.Layout != (uint)D3D12_TEXTURE_LAYOUT.D3D12_TEXTURE_LAYOUT_ROW_MAJOR ||
            address % sizeof(uint) != 0 ||
            !GuestBufferRange.TryCreate(address, resource.Width, buffer.FirstElement, buffer.NumElements,
                stride, out var range))
        {
            return false;
        }

        prefix = new GuestBufferRange(range.Start, (ulong)count * stride);

        return true;
    }
}
