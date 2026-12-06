// /*
//  * @file PrivateTextureUploadProbe.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Textures\PrivateTextureUploadProbe.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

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
    private static void VerifyRetiredPrivateTextureUpload(
        nint queue)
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

        var lookupDescription = RasterTexture(
            width: width,
            height: 1,
            flags: 0);

        lookupDescription.Format = (uint)DXGI_FORMAT.DXGI_FORMAT_R32G32B32A32_FLOAT;
        lookupDescription.Layout = consoleLinearLayout;

        var retiredDescription = RasterTexture(
            width: width,
            height: oldTargetHeight,
            flags: renderTargetFlag);

        if (!ResourceFootprint(
                description: retiredDescription,
                info: out var oldBacking)
            || !TryPlanTextureTexture(
                description: lookupDescription,
                plan: out var plan)
            || plan is null
            || !TryGetDirectLinearUploadRange(
                plan: plan,
                sourceOffset: out var sourceOffset)
            || lookupOffset + plan.Layout.Size > oldBacking.Size)
        {
            throw new InvalidOperationException(message: "Private texture replay layout unavailable.");
        }

        var memory = AllocateBacking(
            size: oldBacking.Size,
            alignment: oldBacking.Alignment);

        RequireHostObject(
            value: memory,
            name: "private texture replay backing");

        nint previous = 0, guest = 0, readback = 0;

        try
        {
            var address = (ulong)(nuint)memory + lookupOffset;
            var expected = new byte[width * bytesPerTexel];
            var components = MemoryMarshal.Cast<byte, float>(span: expected.AsSpan());

            for (var componentIndex = 0; componentIndex < components.Length; componentIndex++)
            {
                components[index: componentIndex] = (float)componentIndex / components.Length;
            }

            expected
                .AsSpan()
                .CopyTo(
                    destination: new Span<byte>(
                        pointer: (void*)(nuint)(address + sourceOffset),
                        length: expected.Length));

            var properties = new GraphicsHeapProperties { Kind = 1, CreationNodes = 1, VisibleNodes = 1 };
            var iid = ResourceId;

            CheckHostResult(
                resultCode: NewResource(
                    description: retiredDescription,
                    properties: properties,
                    flags: 0,
                    address: (nuint)memory,
                    heap: 0,
                    owned: 0,
                    iid: &iid,
                    output: &previous),
                operation: "previous GPU texture reservation");

            CheckHostResult(
                resultCode: MaterializeHostResource(
                    value: previous,
                    host: out var _),
                operation: "previous GPU texture");

            CheckHostResult(
                resultCode: NewResource(
                    description: lookupDescription,
                    properties: properties,
                    flags: 0,
                    address: address,
                    heap: 0,
                    owned: 0,
                    iid: &iid,
                    output: &guest),
                operation: "private UI lookup texture");

            CheckHostResult(
                resultCode: MaterializeHostResource(
                    value: guest,
                    host: out var texture),
                operation: "private UI lookup host texture");

            var view = new D3D12_SHADER_RESOURCE_VIEW_DESC
            {
                Format = (DXGI_FORMAT)lookupDescription.Format,
                ViewDimension = D3D12_SRV_DIMENSION.D3D12_SRV_DIMENSION_TEXTURE2D,
                Shader4ComponentMapping = textureComponentMapping
            };

            view.Anonymous.Texture2D.MipLevels = 1;
            var descriptor = stackalloc byte[(int)DescriptorStride(kind: shaderResourceHeapKind)];
            var handle = (ulong)(nuint)descriptor;

            RecordDescriptor(
                kind: 18,
                heapKind: shaderResourceHeapKind,
                handle: handle,
                resource: guest,
                counter: 0,
                description: (uint*)&view,
                words: sizeof(D3D12_SHADER_RESOURCE_VIEW_DESC) / sizeof(uint));

            if (!TryReadMappingRecord(
                    address: handle,
                    result: out DescriptorToken token))
            {
                throw new InvalidOperationException(message: "Private UI lookup descriptor unavailable.");
            }

            var viewBytes = new ReadOnlySpan<byte>(
                pointer: &view,
                length: sizeof(D3D12_SHADER_RESOURCE_VIEW_DESC)).ToArray();

            var source = new TextureSource(
                Handle: handle,
                Token: token.Id,
                Kind: token.Kind,
                Resource: guest,
                Generation: ((ResourceObject*)guest)->Generation,
                Description: viewBytes);

            var binding = new PlanarColorTextureBinding(
                Source: source,
                Host: texture);

            if (UploadSampledTextureView(
                    queue: queue,
                    binding: binding,
                    failure: out var live)
                || !live.Contains(
                    value: nameof(MappedTextureSnapshotStatus.LiveGpuReservation),
                    comparisonType: StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    message: $"Private UI lookup did not reject a live GPU reservation. {live}");
            }

            var shaderInputAddress = address + sourceOffset;
            Span<byte> shaderInput = stackalloc byte[shaderInputBytes];
            shaderInput.Fill(value: untouchedShaderInput);

            if (TryReadCpuShaderInput(
                    address: shaderInputAddress,
                    destination: shaderInput,
                    reason: out var liveShaderInput)
                || !liveShaderInput.Contains(
                    value: nameof(MappedTextureSnapshotStatus.LiveGpuReservation),
                    comparisonType: StringComparison.Ordinal)
                || shaderInput.IndexOfAnyExcept(value: untouchedShaderInput) >= 0)
            {
                throw new InvalidOperationException(
                    message:
                    $"Private shader input read did not leave its destination untouched under a live GPU reservation. {liveShaderInput}");
            }

            ReleaseProbe(value: ref previous);

            if (!TryReadCpuShaderInput(
                    address: shaderInputAddress,
                    destination: shaderInput,
                    reason: out var retiredShaderInput)
                || !shaderInput.SequenceEqual(
                    other: expected.AsSpan(
                        start: 0,
                        length: shaderInputBytes)))
            {
                throw new InvalidOperationException(
                    message:
                    $"Private shader input read failed its byte check after GPU reservation retirement. {retiredShaderInput}");
            }

            Console.WriteLine(
                value: "[graphics-probe] Private shader input snapshot passed live refusal and retired byte checks.");

            if (UploadSampledTextureView(
                    queue: queue,
                    binding: binding,
                    failure: out var strict,
                    requireBackingIdentity: true)
                || !strict.Contains(
                    value: nameof(MappedTextureSnapshotStatus.Untracked),
                    comparisonType: StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    message: $"Strict sampled upload accepted retired private memory. {strict}");
            }

            if (!UploadSampledTextureView(
                    queue: queue,
                    binding: binding,
                    failure: out var failure))
            {
                throw new InvalidOperationException(message: $"Full private UI lookup upload failed. {failure}");
            }

            CheckHostResult(
                resultCode: CreateHostResource(
                    description: HostBufferDescription(bytes: plan.Bytes),
                    heapKind: 3,
                    state: CopyDestination,
                    output: &readback),
                operation: "private UI lookup readback");

            using var copy = AcquireUtilityContext(
                uploadBytes: 0,
                descriptorCount: 0);

            var footprint = new HostTextureTransferFootprint(
                Subresource: 0,
                Format: lookupDescription.Format,
                Width: width,
                Height: 1,
                RowPitch: plan.Pitches[0],
                Offset: 0);

            TransitionHostResource(
                list: copy.List,
                resource: texture,
                before: 0,
                after: CopySource);

            RecordHostTextureTransfer(
                list: copy.List,
                texture: texture,
                buffer: readback,
                bufferBytes: plan.Bytes,
                footprint: footprint,
                upload: false);

            TransitionHostResource(
                list: copy.List,
                resource: texture,
                before: CopySource,
                after: 0);

            copy.SubmitAndWait(queue: queue);

            var pixels = ReadRasterPixels(
                readback: readback,
                width: width,
                height: 1,
                pitch: checked((int)plan.Pitches[0]),
                bytesPerPixel: bytesPerTexel);

            if (!pixels
                    .AsSpan()
                    .SequenceEqual(other: expected))
            {
                throw new InvalidOperationException(
                    message: "Private UI lookup GPU readback differs from the authored texels.");
            }

            Console.WriteLine(
                value: "[graphics-probe] Private UI lookup upload passed retired range and GPU byte checks.");
        }
        finally
        {
            ReleaseHostObject(value: readback);
            ReleaseProbe(value: ref guest);
            ReleaseProbe(value: ref previous);
            NativeMemory.AlignedFree(ptr: (void*)memory);
        }
    }
}
