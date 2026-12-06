// /*
//  * @file TitleThreads.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Loader\Threads\TitleThreads.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.Runtime.ExceptionServices;
using IraRationis.Loader.Images;

namespace IraRationis.Loader.Threads;

public sealed class TitleThreads
{
    private readonly List<LoadedImage> _attached = [];

    private readonly Lock _gate = new();

    private readonly HashSet<nuint> _quiet = [];

    public uint RunMain(
        LoadedImage main,
        IReadOnlyList<LoadedImage> dependencies)
    {
        var result = 0U;
        var failure = (ExceptionDispatchInfo?)null;

        var stackSize = checked((int)Math.Max(
            val1: 1UL << 20,
            val2: main.Info.StackReserve));

        var thread = new Thread(
            start: () =>
            {
                try
                {
                    foreach (var image in dependencies)
                    {
                        Console.WriteLine(value: $"[launch] Attaching {image.Path}");

                        Attach(image: image);

                        Console.WriteLine(value: "[launch] Attached.");
                    }

                    Console.WriteLine(value: "[launch] Main image TLS callbacks.");

                    Attach(image: main);

                    Console.WriteLine(value: "[launch] Calling native entry point.");

                    result = main.ExecuteEntry();
                }
                catch (Exception exception)
                {
                    failure = ExceptionDispatchInfo.Capture(source: exception);
                }
            },
            maxStackSize: stackSize)
        {
            Name = "title-main"
        };

        thread.Start();

        thread.Join();

        failure?.Throw();

        // Do not unmap: native workers may still hold pointers. The host exits after this call.
        return result;
    }

    public void Attach(
        LoadedImage image)
    {
        image.Notify(
            reason: 1,
            dllMain: true);

        lock (_gate)
        {
            _attached.Add(item: image);
        }
    }

    public bool? DisableThreadCalls(
        nuint address)
    {
        lock (_gate)
        {
            var image = _attached.Find(match: item => item.BaseAddress == address);

            if (image is null)
            {
                return null;
            }

            if (image.Info.Tls is not null)
            {
                return false;
            }

            _quiet.Add(item: address);

            return true;
        }
    }

    public void NotifyThread(
        bool attaching)
    {
        var snapshot = Snapshot();

        if (!attaching)
        {
            Array.Reverse(array: snapshot);
        }

        foreach ((var image, var dllMain) in snapshot)
        {
            image.Notify(
                reason: attaching
                    ? 2U
                    : 3U,
                dllMain: dllMain);
        }
    }

    private (LoadedImage Image, bool DllMain)[] Snapshot()
    {
        lock (_gate)
        {
            return _attached
                .Select(selector: image => (image, !_quiet.Contains(item: image.BaseAddress)))
                .ToArray();
        }
    }
}
