/*
 * @file PrivateTextureUploadProbe.cs
 * @description Verifies private shader input reads and sampled uploads across GPU reservation retirement.
 * @author Damon William
 * @date 2026-12-04
 */

using System.Runtime.InteropServices;
using IraRationis.Graphics.Descriptors.Models;
using IraRationis.Graphics.Device.Models;
using IraRationis.Graphics.Resources.Models;
using IraRationis.Graphics.Textures.Models;
using TerraFX.Interop.DirectX;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private static void VerifyRetiredPrivateTextureUpload(nint queue)
    {
        if (_captureMappedTextureBacking is null)
        {
            return;
        }

        const int width = 256;
        const int bytesPerTexel = 4 * sizeof(float);
        const int oldTargetHeight = 32;
        const int lookupOffset = width * bytesPerTexel;
        const int shaderInputBytes = 4 * sizeof(float);
        const byte untouchedShaderInput = 0xCD;
        const uint consoleLinearLayout = 0x100;
        const uint textureComponentMapping = 0x1688;
        const uint shaderResourceHeapKind = (uint)D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV;
        const uint renderTargetFlag = (uint)D3D12_RESOURCE_FLAGS.D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET;
        var lookupDescription = RasterTexture(width, 1, 0);
        lookupDescription.Format = (uint)DXGI_FORMAT.DXGI_FORMAT_R32G32B32A32_FLOAT;
        lookupDescription.Layout = consoleLinearLayout;
        var retiredDescription = RasterTexture(width, oldTargetHeight, renderTargetFlag);

        if (!ResourceFootprint(retiredDescription, out var oldBacking) ||
            !TryPlanTextureTexture(lookupDescription, out var plan) || plan is null ||
            !TryGetDirectLinearUploadRange(plan, out var sourceOffset) ||
            (ulong)lookupOffset + plan.Layout.Size > oldBacking.Size)
        {
            throw new InvalidOperationException("Private texture replay layout unavailable.");
        }

        var memory = AllocateBacking(oldBacking.Size, oldBacking.Alignment);
        RequireHostObject(memory, "private texture replay backing");

        nint previous = 0, guest = 0, readback = 0;

        try
        {
            var address = (ulong)(nuint)memory + lookupOffset;
            var expected = new byte[width * bytesPerTexel];
            var components = MemoryMarshal.Cast<byte, float>(expected.AsSpan());

            for (var componentIndex = 0; componentIndex < components.Length; componentIndex++)
            {
                components[componentIndex] = (float)componentIndex / components.Length;
            }

            expected.AsSpan().CopyTo(new Span<byte>((void*)(nuint)(address + sourceOffset), expected.Length));
            var properties = new GraphicsHeapProperties { Kind = 1, CreationNodes = 1, VisibleNodes = 1 };
            var iid = ResourceId;

            CheckHostResult(NewResource(retiredDescription, properties, 0, (ulong)(nuint)memory, 0, 0, &iid, &previous),
                "previous GPU texture reservation");
            CheckHostResult(MaterializeHostResource(previous, out _), "previous GPU texture");
            CheckHostResult(NewResource(lookupDescription, properties, 0, address, 0, 0, &iid, &guest),
                "private UI lookup texture");
            CheckHostResult(MaterializeHostResource(guest, out var texture), "private UI lookup host texture");

            var view = new D3D12_SHADER_RESOURCE_VIEW_DESC
            {
                Format = (DXGI_FORMAT)lookupDescription.Format,
                ViewDimension = D3D12_SRV_DIMENSION.D3D12_SRV_DIMENSION_TEXTURE2D,
                Shader4ComponentMapping = textureComponentMapping
            };
            view.Anonymous.Texture2D.MipLevels = 1;
            var descriptor = stackalloc byte[(int)DescriptorStride(shaderResourceHeapKind)];
            var handle = (ulong)(nuint)descriptor;
            RecordDescriptor(18, shaderResourceHeapKind, handle, guest, 0, (uint*)&view,
                sizeof(D3D12_SHADER_RESOURCE_VIEW_DESC) / sizeof(uint));

            if (!TryReadMappingRecord(handle, out DescriptorToken token))
            {
                throw new InvalidOperationException("Private UI lookup descriptor unavailable.");
            }

            var viewBytes = new ReadOnlySpan<byte>(&view, sizeof(D3D12_SHADER_RESOURCE_VIEW_DESC)).ToArray();
            var source = new TextureSource(handle, token.Id, token.Kind, guest, ((ResourceObject*)guest)->Generation,
                viewBytes);
            var binding = new PlanarColorTextureBinding(source, texture);

            if (UploadSampledTextureView(queue, binding, out var live) ||
                !live.Contains(nameof(MappedTextureSnapshotStatus.LiveGpuReservation), StringComparison.Ordinal))
            {
                throw new InvalidOperationException($"Private UI lookup did not reject a live GPU reservation. {live}");
            }

            var shaderInputAddress = address + sourceOffset;
            Span<byte> shaderInput = stackalloc byte[shaderInputBytes];
            shaderInput.Fill(untouchedShaderInput);

            if (TryReadCpuShaderInput(shaderInputAddress, shaderInput, out var liveShaderInput) ||
                !liveShaderInput.Contains(nameof(MappedTextureSnapshotStatus.LiveGpuReservation), StringComparison.Ordinal) ||
                shaderInput.IndexOfAnyExcept(untouchedShaderInput) >= 0)
            {
                throw new InvalidOperationException(
                    $"Private shader input read did not leave its destination untouched under a live GPU reservation. {liveShaderInput}");
            }

            ReleaseProbe(ref previous);

            if (!TryReadCpuShaderInput(shaderInputAddress, shaderInput, out var retiredShaderInput) ||
                !shaderInput.SequenceEqual(expected.AsSpan(0, shaderInputBytes)))
            {
                throw new InvalidOperationException(
                    $"Private shader input read failed its byte check after GPU reservation retirement. {retiredShaderInput}");
            }

            Console.WriteLine("[graphics-probe] Private shader input snapshot passed live refusal and retired byte checks.");

            if (UploadSampledTextureView(queue, binding, out var strict, requireBackingIdentity: true) ||
                !strict.Contains(nameof(MappedTextureSnapshotStatus.Untracked), StringComparison.Ordinal))
            {
                throw new InvalidOperationException($"Strict sampled upload accepted retired private memory. {strict}");
            }

            if (!UploadSampledTextureView(queue, binding, out var failure))
            {
                throw new InvalidOperationException($"Full private UI lookup upload failed. {failure}");
            }

            CheckHostResult(CreateHostResource(HostBufferDescription(plan.Bytes), 3, CopyDestination, &readback),
                "private UI lookup readback");
            using var copy = AcquireUtilityContext(0, 0);
            var footprint = new HostTextureTransferFootprint(0, lookupDescription.Format, width, 1, plan.Pitches[0], 0);
            TransitionHostResource(copy.List, texture, 0, CopySource);
            RecordHostTextureTransfer(copy.List, texture, readback, plan.Bytes, footprint, false);
            TransitionHostResource(copy.List, texture, CopySource, 0);
            copy.SubmitAndWait(queue);

            var pixels = ReadRasterPixels(readback, width, 1, checked((int)plan.Pitches[0]), bytesPerTexel);

            if (!pixels.AsSpan().SequenceEqual(expected))
            {
                throw new InvalidOperationException("Private UI lookup GPU readback differs from the authored texels.");
            }

            Console.WriteLine("[graphics-probe] Private UI lookup upload passed retired range and GPU byte checks.");
        }
        finally
        {
            ReleaseHostObject(readback);
            ReleaseProbe(ref guest);
            ReleaseProbe(ref previous);
            NativeMemory.AlignedFree((void*)memory);
        }
    }
}
