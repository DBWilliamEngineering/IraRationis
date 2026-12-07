namespace IraRationis.Graphics.Commands.Models;

internal readonly record struct NativeQueryReadback(
    nint HostReadback,
    nint Destination,
    long Generation,
    ulong Address,
    ulong Offset,
    ulong Bytes);
