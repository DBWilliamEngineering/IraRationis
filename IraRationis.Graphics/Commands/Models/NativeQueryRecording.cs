namespace IraRationis.Graphics.Commands.Models;

// All query state belongs to one command recording, including detached recordings.
// The host heap is retained by RecordedCommandState.HostViews until retirement.
internal sealed class NativeQueryRecording(
    nint host,
    uint kind,
    uint count)
{
    internal readonly Dictionary<uint, uint> Active = new();

    internal readonly Dictionary<uint, uint> Completed = new();

    internal nint Host
    {
        get;
    } = host;

    internal uint Kind
    {
        get;
    } = kind;

    internal uint Count
    {
        get;
    } = count;
}
