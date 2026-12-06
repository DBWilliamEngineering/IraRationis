// /*
//  * @file DescriptorBindingCatalog.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Descriptors\DescriptorBindingCatalog.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using IraRationis.Graphics.Descriptors.Models;

namespace IraRationis.Graphics.Descriptors;

/// <summary>
///     Owner-thread catalog for explicitly registered host buffers. Ids are logical
///     identities, not native addresses. A new registration cannot revive a stale view.
///     Native object ownership remains with the caller until all referencing fences finish.
/// </summary>
internal sealed class DescriptorBindingCatalog
{
    private readonly int _capacity;

    private readonly int _owner = Environment.CurrentManagedThreadId;

    private readonly Dictionary<ulong, DescriptorBindingCatalogResourceEntry> _resources = [];

    private ulong _generation;

    internal DescriptorBindingCatalog(
        int capacity = 1024)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(
            value: capacity,
            other: 1);

        ArgumentOutOfRangeException.ThrowIfGreaterThan(
            value: capacity,
            other: 65536);

        _capacity = capacity;
    }

    internal DescriptorResourceIdentity Register(
        ulong id,
        ulong length,
        bool writable)
    {
        CheckOwner();

        if (id == 0 || length == 0 || _resources.ContainsKey(key: id))
        {
            throw new ArgumentException(message: "Expected a unique nonzero buffer identity and length.");
        }

        if (_resources.Count == _capacity || _generation == ulong.MaxValue)
        {
            throw new InvalidOperationException(
                message: "Descriptor resource catalog capacity or generation exhausted.");
        }

        var identity = new DescriptorResourceIdentity(
            Id: id,
            Generation: ++_generation);

        _resources.Add(
            key: id,
            value: new DescriptorBindingCatalogResourceEntry(
                identity: identity,
                length: length,
                writable: writable));

        return identity;
    }

    internal void Remove(
        DescriptorResourceIdentity identity)
    {
        CheckOwner();

        var entry = Resolve(identity: identity);

        if (entry.Pins != 0)
        {
            throw new InvalidOperationException(
                message: "Cannot remove a resource referenced by an active or in-flight table.");
        }

        _resources.Remove(key: identity.Id);
    }

    internal void Validate(
        ComputeBufferTable table)
    {
        CheckOwner();

        ValidateView(
            view: table.Constant,
            expectedKind: BufferViewKind.Constant);

        ValidateView(
            view: table.Input,
            expectedKind: BufferViewKind.ShaderResource);

        ValidateView(
            view: table.Output,
            expectedKind: BufferViewKind.UnorderedAccess);

        // This first contract excludes simultaneous read and write views of the same
        // resource, even for nonoverlapping ranges. It does not model alias heaps.
        if (table.Output.Resource == table.Constant.Resource || table.Output.Resource == table.Input.Resource)
        {
            throw new InvalidOperationException(
                message: "A writable buffer cannot also be bound for reading in this table.");
        }
    }

    internal void Pin(
        ComputeBufferTable table)
    {
        Validate(table: table);

        var constant = Resolve(identity: table.Constant.Resource);
        var input = Resolve(identity: table.Input.Resource);
        var output = Resolve(identity: table.Output.Resource);

        if (constant.Pins == int.MaxValue || input.Pins == int.MaxValue || output.Pins == int.MaxValue)
        {
            throw new InvalidOperationException(message: "Descriptor resource pin count exhausted.");
        }

        constant.Pins++;

        if (!ReferenceEquals(
                objA: constant,
                objB: input))
        {
            input.Pins++;
        }

        output.Pins++;
    }

    internal void Unpin(
        ComputeBufferTable table)
    {
        CheckOwner();

        var constant = Resolve(identity: table.Constant.Resource);
        var input = Resolve(identity: table.Input.Resource);
        var output = Resolve(identity: table.Output.Resource);

        if (constant.Pins <= 0 || input.Pins <= 0 || output.Pins <= 0)
        {
            throw new InvalidOperationException(message: "Descriptor resource pin count underflow.");
        }

        constant.Pins--;

        if (!ReferenceEquals(
                objA: constant,
                objB: input))
        {
            input.Pins--;
        }

        output.Pins--;
    }

    private void ValidateView(
        BufferDescriptor view,
        BufferViewKind expectedKind)
    {
        var resource = Resolve(identity: view.Resource);

        if (view.Kind != expectedKind
            || view.Length == 0
            || view.Offset > resource.Length
            || view.Length > resource.Length - view.Offset)
        {
            throw new ArgumentException(message: "Descriptor kind or buffer range is invalid.");
        }

        if (view.Kind == BufferViewKind.Constant)
        {
            if ((view.Offset & 255UL) != 0 || (view.Length & 255UL) != 0 || view.Length > 65536)
            {
                throw new ArgumentException(message: "CBV requires a 256-byte aligned range of at most 64 KiB.");
            }

            return;
        }

        // This path is specifically for R32_UINT typed views, not raw or structured buffers.
        if ((view.Offset & 3UL) != 0 || (view.Length & 3UL) != 0 || view.Length / 4 > uint.MaxValue)
        {
            throw new ArgumentException(message: "R32_UINT descriptors require aligned, representable element ranges.");
        }

        if (view.Kind == BufferViewKind.UnorderedAccess && !resource.Writable)
        {
            throw new InvalidOperationException(message: "UAV requires a resource registered for unordered access.");
        }
    }

    private DescriptorBindingCatalogResourceEntry Resolve(
        DescriptorResourceIdentity identity)
    {
        if (!_resources.TryGetValue(
                key: identity.Id,
                value: out var entry)
            || entry.Identity != identity)
        {
            throw new InvalidOperationException(
                message: "Descriptor references an unknown or stale resource generation.");
        }

        return entry;
    }

    private void CheckOwner()
    {
        if (Environment.CurrentManagedThreadId != _owner)
        {
            throw new InvalidOperationException(message: "Descriptor catalog is owned by its creating thread.");
        }
    }
}
