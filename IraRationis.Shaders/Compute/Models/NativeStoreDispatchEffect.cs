namespace IraRationis.Shaders.Compute.Models;

/// <summary>A write at a dispatch-relative byte offset, which can exceed the
/// original instruction's immediate displacement. Values are DWORD bit patterns.</summary>
public readonly record struct NativeStoreDispatchEffect(
    uint Offset,
    int Width,
    uint First,
    uint Second,
    uint Third,
    uint Fourth);
