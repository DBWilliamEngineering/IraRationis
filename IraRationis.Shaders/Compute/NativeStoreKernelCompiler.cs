using System.Globalization;
using System.Text;
using IraRationis.Shaders.Compute.Models;

namespace IraRationis.Shaders.Compute;

public enum NativeStoreKernelLayout : byte
{
    RawScalar,
    TypedScalar,
    TypedIndexed,
    RawStrided,
    StructuredScalar,
    StructuredIndexed
}

/// <summary>Normalized host ABI: UAV u0, with one root constant at b0 for indexed or strided kernels.
/// A caller must still resolve the guest root, validate the live view and dispatch extent, and establish resource authority.</summary>
public readonly record struct NativeStoreKernel(
    NativeStoreKernelLayout Layout,
    string Source)
{
    public bool RequiresConstant
    {
        get
        {
            return Layout is NativeStoreKernelLayout.TypedIndexed or NativeStoreKernelLayout.RawStrided;
        }
    }
}

/// <summary>Emits genuine HLSL for the complete proved constant-store family, never a guessed shader body.</summary>
public static class NativeStoreKernelCompiler
{
    public static bool TryLower(NativeBufferStorePlan plan, out NativeStoreKernel kernel)
    {
        kernel = default;

        if (plan.WordsPerStore is < 1 or > 4
            || plan.Output is not { Kind: 3, RootKind: 3, DescriptorDwords: 4 }
            || (plan.RecordStores.IsDefault && !plan.RelocatedScalarTable && plan.FixedIndexedGroupWidth == 0 && plan.Output.TableDword != 0))
        {
            return false;
        }

        var scalar = plan.FixedIndexedGroupWidth != 0
            ? plan.Output.ShapeOrStride
            : plan.Strided
            ? (uint)plan.WordsPerStore * sizeof(uint)
            : plan.Indexed ? NativeBufferStorePlan.IndexedGroupWidth : 0U;

        if (!plan.TryGetWriteWords(
                groupsX: 1,
                groupsY: 1,
                groupsZ: 1,
                elementCount: scalar,
                viewWords: int.MaxValue,
                writeWords: out var extent)
            || extent == 0)
        {
            return false;
        }

        if (plan.Typed)
        {
            if (plan.Output.ShapeOrStride != sizeof(uint)
                || plan.WordsPerStore != 1
                || plan.First != 0 || plan.Second != 0 || plan.Third != 0 || plan.Fourth != 0
                || plan.RelocatedScalarTable || plan.Strided || plan.ByteOffset != 0)
            {
                return false;
            }

            kernel = new NativeStoreKernel(
                plan.Indexed ? NativeStoreKernelLayout.TypedIndexed : NativeStoreKernelLayout.TypedScalar,
                plan.Indexed ? TypedIndexed : TypedScalar);

            return true;
        }

        if (plan.Output.ShapeOrStride != 1)
        {
            return TryLowerStructured(plan, out kernel);
        }

        // The normalized raw UAV is not a substitute for arbitrary structured views.
        if (plan.Output.ShapeOrStride != 1 || (plan.Indexed && !plan.Strided))
        {
            return false;
        }

        var source = new StringBuilder(512);
        source.AppendLine("RWByteAddressBuffer Output : register(u0);");

        if (plan.Strided)
        {
            EmitStrided(source: source, plan: plan);
            kernel = new NativeStoreKernel(NativeStoreKernelLayout.RawStrided, source.ToString());

            return true;
        }

        source.AppendLine("[numthreads(1,1,1)] void main(uint3 id : SV_DispatchThreadID) {");
        source.AppendLine("  uint size; Output.GetDimensions(size);");
        source.Append("  if (any(id != uint3(0,0,0)) || size < ");
        AppendUInt(source, checked((uint)extent * sizeof(uint)));
        source.AppendLine(") return;");

        var first = new NativeScalarStore(plan.ByteOffset, plan.WordsPerStore, plan.First,
            plan.Second, plan.Third, plan.Fourth);

        if (!plan.ScalarStores.IsDefault)
        {
            foreach (var store in plan.ScalarStores)
            {
                EmitStore(source, store, dynamicAddress: false);
            }
        }
        else if (plan.RelocatedScalarTable)
        {
            foreach (var offset in plan.ScalarStoreOffsets)
            {
                EmitStore(source, first with { Offset = offset }, dynamicAddress: false);
            }
        }
        else
        {
            EmitStore(source, first, dynamicAddress: false);
        }

        source.AppendLine("}");
        kernel = new NativeStoreKernel(NativeStoreKernelLayout.RawScalar, source.ToString());

        return true;
    }

    private static bool TryLowerStructured(NativeBufferStorePlan plan, out NativeStoreKernel kernel)
    {
        kernel = default;
        var stride = plan.Output.ShapeOrStride;
        var indexed = plan.FixedIndexedGroupWidth != 0;

        if (stride is < sizeof(uint) or > 2048 || stride % sizeof(uint) != 0
            || plan.Typed || plan.RelocatedScalarTable || !plan.ScalarStores.IsDefaultOrEmpty
            || !plan.ScalarStoreOffsets.IsDefaultOrEmpty || plan.Indexed != indexed || plan.Strided != indexed
            || (ulong)plan.ByteOffset + (uint)plan.WordsPerStore * sizeof(uint) > stride
            || (!plan.RecordStores.IsDefault && !plan.TryGetRecordExtent(out var _)))
        {
            return false;
        }

        var source = new StringBuilder(512);
        source.Append("struct Record { uint Words[").Append((stride / sizeof(uint)).ToString(CultureInfo.InvariantCulture)).AppendLine("]; };");
        source.AppendLine("RWStructuredBuffer<Record> Output : register(u0);");
        source.Append("[numthreads(").Append((indexed ? plan.FixedIndexedGroupWidth : 1U).ToString(CultureInfo.InvariantCulture))
            .AppendLine(",1,1)] void main(uint3 id : SV_DispatchThreadID) {");
        source.AppendLine("  uint elements, stride; Output.GetDimensions(elements, stride);");
        source.Append("  if (id.y != 0 || id.z != 0 || id.x >= elements || stride != ");
        AppendUInt(source, stride);
        source.AppendLine(") return;");

        if (!indexed)
        {
            source.AppendLine("  if (id.x != 0) return;");
        }

        var effect = new NativeScalarStore(plan.ByteOffset, plan.WordsPerStore, plan.First,
            plan.Second, plan.Third, plan.Fourth);
        if (plan.RecordStores.IsDefault)
        {
            EmitStructuredStore(source, effect);
        }
        else
        {
            foreach (var store in plan.RecordStores)
            {
                EmitStructuredStore(source, store);
            }
        }

        source.AppendLine("}");
        kernel = new NativeStoreKernel(indexed ? NativeStoreKernelLayout.StructuredIndexed : NativeStoreKernelLayout.StructuredScalar,
            source.ToString());
        return true;
    }

    private static void EmitStructuredStore(StringBuilder source, NativeScalarStore effect)
    {
        Span<uint> values = stackalloc uint[4];
        effect.CopyWords(values);
        for (var i = 0; i < effect.Width; i++)
        {
            source.Append("  Output[id.x].Words[").Append((effect.Offset / sizeof(uint) + (uint)i).ToString(CultureInfo.InvariantCulture))
                .Append("] = 0x").Append(values[i].ToString("X8", CultureInfo.InvariantCulture)).AppendLine("u;");
        }
    }

    private static void EmitStrided(StringBuilder source, NativeBufferStorePlan plan)
    {
        var store = new NativeScalarStore(0, plan.WordsPerStore, plan.First,
            plan.Second, plan.Third, plan.Fourth);
        var bytes = (uint)plan.WordsPerStore * sizeof(uint);
        source.AppendLine("cbuffer Arguments : register(b0) { uint StrideBytes; };");
        source.AppendLine("[numthreads(64,1,1)] void main(uint3 id : SV_DispatchThreadID) {");
        source.AppendLine("  uint size; Output.GetDimensions(size);");
        source.Append("  const uint width = ");
        AppendUInt(source, bytes);
        source.AppendLine(";");
        source.AppendLine("  if (id.y != 0 || id.z != 0 || size < width || StrideBytes < width || (StrideBytes & 3u) != 0) return;");
        source.AppendLine("  if (id.x > (size - width) / StrideBytes) return;");
        source.AppendLine("  uint address = id.x * StrideBytes;");
        EmitStore(source, store, dynamicAddress: true);
        source.AppendLine("}");
    }

    private static void EmitStore(StringBuilder source, NativeScalarStore store, bool dynamicAddress)
    {
        Span<uint> words = stackalloc uint[4];
        store.CopyWords(destination: words);
        source.Append("  Output.Store");

        if (store.Width != 1)
        {
            source.Append(store.Width.ToString(CultureInfo.InvariantCulture));
        }

        source.Append('(');

        if (dynamicAddress)
        {
            source.Append("address");
        }
        else
        {
            AppendUInt(source, store.Offset);
        }

        source.Append(", ");

        if (store.Width != 1)
        {
            source.Append("uint").Append(store.Width.ToString(CultureInfo.InvariantCulture)).Append('(');
        }

        for (var i = 0; i < store.Width; i++)
        {
            if (i != 0)
            {
                source.Append(", ");
            }

            source.Append("0x").Append(words[i].ToString("X8", CultureInfo.InvariantCulture)).Append('u');
        }

        if (store.Width != 1)
        {
            source.Append(')');
        }

        source.AppendLine(");");
    }

    private static void AppendUInt(StringBuilder source, uint value)
    {
        source.Append(value.ToString(CultureInfo.InvariantCulture)).Append('u');
    }

    private const string TypedScalar = """
        RWBuffer<uint> Output : register(u0);
        [numthreads(1,1,1)] void main(uint3 id : SV_DispatchThreadID) {
            uint elements; Output.GetDimensions(elements);
            if (all(id == uint3(0,0,0)) && elements != 0) Output[0] = 0u;
        }
        """;

    private const string TypedIndexed = """
        RWBuffer<uint> Output : register(u0);
        cbuffer Arguments : register(b0) { uint Count; };
        [numthreads(64,1,1)] void main(uint3 id : SV_DispatchThreadID) {
            uint elements; Output.GetDimensions(elements);
            if (id.y == 0 && id.z == 0 && id.x < min(Count, elements)) Output[id.x] = 0u;
        }
        """;
}
