// /*
//  * @file RootSignatureProbe.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\RootSignatures\RootSignatureProbe.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    public static void VerifyRootSignatureAbi(
        nint device)
    {
        var create = (delegate* unmanaged[Stdcall]<nint, uint, byte*, nuint, Guid*, nint*, int>)Slot(
            value: device,
            index: 16);

        var id = RootSignatureId;
        var root = (nint)0;
        var parent = (nint)0;
        var queried = (nint)0;

        // Synthetic opaque data, intentionally not a GPU-validated root signature.
        var bytes = stackalloc byte[8] { 0x44, 0x58, 0x42, 0x43, 1, 2, 3, 4 };

        try
        {
            if (create(
                    device,
                    0,
                    bytes,
                    8,
                    &id,
                    &root)
                != 0
                || !IsRootSignature(value: root))
            {
                throw new InvalidOperationException(message: "Root signature creation failed.");
            }

            bytes[4] = 99;

            if (RootSignatureBlob(value: root)
                    .Length
                != 8
                || RootSignatureBlob(value: root)[index: 4] != 1)
            {
                throw new InvalidOperationException(message: "Root signature does not own its blob.");
            }

            var query = (delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)Slot(
                value: root,
                index: 0);

            var child = ChildId;

            if (query(
                    root,
                    &child,
                    &queried)
                != 0
                || queried != root)
            {
                throw new InvalidOperationException(message: "Root signature QueryInterface failed.");
            }

            _ = Drop(value: queried);

            queried = 0;

            var pageable = PageableId;

            if (query(
                    root,
                    &pageable,
                    &queried)
                != NoInterface
                || queried != 0)
            {
                throw new InvalidOperationException(message: "Root signature incorrectly supports pageable interface.");
            }

            var getDevice = (delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)Slot(
                value: root,
                index: 7);

            var deviceId = DeviceId;

            if (getDevice(
                    root,
                    &deviceId,
                    &parent)
                != 0
                || parent != device)
            {
                throw new InvalidOperationException(message: "Root signature parent device failed.");
            }

            var bad = (nint)1;

            if (create(
                    device,
                    0,
                    null,
                    0,
                    &id,
                    &bad)
                != InvalidArgument
                || bad != 0)
            {
                throw new InvalidOperationException(message: "Root signature accepted an invalid blob.");
            }

            if (create(
                    device,
                    0,
                    bytes,
                    8,
                    &pageable,
                    &bad)
                != NoInterface
                || bad != 0)
            {
                throw new InvalidOperationException(message: "Root signature accepted an unsupported IID.");
            }

            var old = root;

            if (Drop(value: root) != 0)
            {
                root = 0;

                throw new InvalidOperationException(message: "Root signature reference count did not reach zero.");
            }

            root = 0;

            if (IsRootSignature(value: old))
            {
                throw new InvalidOperationException(message: "Root signature registry retained a released object.");
            }
        }
        finally
        {
            if (queried != 0)
            {
                _ = Drop(value: queried);
            }

            if (parent != 0)
            {
                _ = Drop(value: parent);
            }

            if (root != 0)
            {
                _ = Drop(value: root);
            }
        }
    }
}
