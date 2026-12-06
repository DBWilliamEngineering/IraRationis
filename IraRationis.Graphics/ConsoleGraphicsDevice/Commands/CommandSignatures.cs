// /*
//  * @file CommandSignatures.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Commands\CommandSignatures.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using IraRationis.Graphics.Commands.Models;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private static readonly Guid CommandSignatureId = new(g: "c36a797c-ec80-4f0a-8985-a7b2475082d1");

    private static nint _commandSignatureTable;

    private static bool IsCommandSignature(
        nint value)
    {
        return value != 0
            && LiveObjects.TryGetValue(
                key: value,
                value: out var table)
            && table == _commandSignatureTable;
    }

    private static void RegisterCommandSignatureMethods(
        nint* device)
    {
        if (sizeof(CommandSignatureDescription) != 24 || sizeof(CommandSignatureObject) != 40)
        {
            throw new InvalidOperationException(message: "Unexpected command signature ABI layout.");
        }

        _commandSignatureTable = (nint)ChildTable(size: 24);

        device[41] =
            (nint)(delegate* unmanaged[Stdcall]<nint, CommandSignatureDescription*, nint, Guid*, nint*, int>)
            &CreateCommandSignature;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int CreateCommandSignature(
        nint self,
        CommandSignatureDescription* description,
        nint root,
        Guid* iid,
        nint* output)
    {
        if (output != null)
        {
            *output = 0;
        }

        if (description == null
            || description->Count > 65536
            || (description->Count != 0 && description->Arguments == null)
            || (root != 0 && !IsRootSignature(value: root)))
        {
            return InvalidArgument;
        }

        if (iid == null
            || (*iid != CommandSignatureId
                && *iid != UnknownId
                && *iid != ObjectId
                && *iid != ChildId
                && *iid != PageableId))
        {
            return NoInterface;
        }

        if (output == null)
        {
            return 1;
        }

        CommandSignatureObject* signature = null;

        var retained = false;

        try
        {
            var words = checked((int)description->Count * 4);

            signature = (CommandSignatureObject*)NativeMemory
                .AllocZeroed(
                    byteCount: (nuint)sizeof(CommandSignatureObject) + (nuint)words * sizeof(uint));

            signature->Header.Table = _commandSignatureTable;
            signature->Header.References = 1;
            signature->Stride = description->Stride;
            signature->Count = description->Count;
            signature->Nodes = description->Nodes;
            signature->Root = root;

            new ReadOnlySpan<uint>(
                pointer: description->Arguments,
                length: words).CopyTo(
                destination: new Span<uint>(
                    pointer: signature + 1,
                    length: words));

            if (root != 0)
            {
                _ = Retain(value: root);

                retained = true;
            }

            LiveObjects[key: (nint)signature] = _commandSignatureTable;
        }
        catch (OutOfMemoryException)
        {
            if (retained)
            {
                _ = Drop(value: root);
            }

            NativeMemory.Free(ptr: signature);

            return OutOfMemory;
        }

        *output = (nint)signature;

        Console.WriteLine(
            value:
            $"[graphics] Command signature: stride={signature->Stride}, arguments={signature->Count}, nodes=0x{signature->Nodes:X} (CPU layout only).");

        return 0;
    }

    private static void ReleaseCommandSignature(
        nint value)
    {
        var root = ((CommandSignatureObject*)value)->Root;

        _ = LiveObjects.TryRemove(
            key: value,
            value: out var _);

        foreach (var key in ResourcePrivateData.Keys)
        {
            if (key.Item1 == value)
            {
                _ = ResourcePrivateData.TryRemove(
                    key: key,
                    value: out var _);
            }
        }

        NativeMemory.Free(ptr: (void*)value);

        if (root != 0)
        {
            _ = Drop(value: root);
        }
    }
}
