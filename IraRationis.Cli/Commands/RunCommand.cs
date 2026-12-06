// /*
//  * @file RunCommand.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Cli\Commands\RunCommand.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

using IraRationis.Cli.Diagnostics;
using IraRationis.Cli.Diagnostics.Models;
using IraRationis.Cli.Media;
using IraRationis.Core.Configuration;
using IraRationis.Core.Hardware;
using IraRationis.Graphics.ConsoleGraphicsDevice;
using IraRationis.Graphics.Device;
using IraRationis.HLE.Audio;
using IraRationis.HLE.Audio.Acp.AcpHalModule;
using IraRationis.HLE.Audio.Apu.XApuModule;
using IraRationis.HLE.Audio.Dsp;
using IraRationis.HLE.Audio.Movie;
using IraRationis.HLE.Graphics;
using IraRationis.HLE.Input.GameInputModule;
using IraRationis.HLE.Kernel;
using IraRationis.HLE.Memory;
using IraRationis.HLE.Memory.XMemModule;
using IraRationis.HLE.Runtime;
using IraRationis.HLE.Runtime.Diagnostics;
using IraRationis.HLE.Runtime.Models;
using IraRationis.HLE.Runtime.Services;
using IraRationis.HLE.Storage;
using IraRationis.Loader.Images;
using IraRationis.Loader.Images.Models;
using IraRationis.Loader.Imports.Models;
using IraRationis.Loader.Instructions;
using IraRationis.Loader.Threads;

namespace IraRationis.Cli.Commands;

internal static class RunCommand
{
    internal static int Execute(
        string executable,
        bool bindOnly,
        bool strict,
        ConsoleModel console,
        UnimplementedPolicy policy)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException(message: "Title execution requires Windows x64.");
        }

        using var startup = RuntimeStartupObservation.Begin();
        using var runtimeBridge = RuntimeBridgeDiagnostics.Begin(writer: Console.Error);
        var runtimeServices = RuntimeServiceHost.CreateFromEnvironment(writer: Console.Error);

        HardwareCapabilityReport.WriteTo(
            writer: Console.Error,
            capabilities: HardwareCapabilityProbe.Capture());

        var path = Path.GetFullPath(path: executable);
        runtimeBridge?.DescribeContext(titlePath: path);

        var titleDirectory =
            Path.GetDirectoryName(path: path) ?? throw new InvalidDataException(message: "Title directory not found.");

        var config = RuntimeConfig.Load();
        var cache = config.CacheSubdirectory(name: "images");

        ConsoleConfiguration.Current = console;

        if (!bindOnly)
        {
            ConsoleGraphicsDevice.ConfigureSampledTextureAuthority(
                reserve: PhysicalPageModule.ReserveTextureGpuBacking,
                retire: PhysicalPageModule.RetireTextureGpuBacking,
                capture: PhysicalPageModule.CaptureSampledTextureBacking);
        }

        var main = LoadMain(
            path: path,
            cache: cache,
            config: config);

        startup?.Mark(phase: StartupPhase.ImageLoaded);

        RuntimeState.SetMainImage(address: main.BaseAddress);

        RuntimeState.SetImagePath(
            address: main.BaseAddress,
            path: path);

        var threads = new TitleThreads();

        using var mediaSample = RuntimeMediaSample.Begin();

        var modules = new List<HleModule>
        {
            KernelThreadModule.Create(threads: threads),
            KernelImageModule.Create(),
            XMemModule.Create(),
            DspModule.Create(),
            RootSignatureModule.Create(),
            FileSystemModule.Create(),
            GameInputModule.Create(),
            PhysicalPageModule.Create(),
            DirectStorageModule.Create(),
            GraphicsDeviceModule.Create(),
            XgModule.Create(),
            AcpHalModule.Create(),
            XApuModule.Create()
        };

        if (mediaSample is not null)
        {
            modules.Add(item: RuntimeMediaSample.CreateModule());
        }

        if (runtimeServices is not null)
        {
            modules.Add(item: RuntimeServiceModule.Create());
        }

        var registry = new HleRegistry(modules: modules);

        var host = strict
            ? new HostPolicy(allow: [])
            : new HostPolicy();

        var resolver = new HleResolver(
            registry: registry,
            host: host,
            observer: runtimeBridge);

        var dependencies = new TitleImages(
            titleDirectory: titleDirectory,
            cacheDirectory: cache,
            wanted: dll => !host.Allows(dll: dll) && !modules.Any(predicate: module => module.Serves(dll: dll)),
            inner: resolver);

        dependencies.MapDependencies(info: main.Info);

        startup?.Mark(phase: StartupPhase.DependenciesMapped);

        var traceMovieAudio = MovieAudioImportTrace.Requested;
        LoadedImage? movieLibrary = null;

        foreach (var image in dependencies.Ordered)
        {
            var original = dependencies.GetOriginalPath(image: image);

            RuntimeState.SetImagePath(
                address: image.BaseAddress,
                path: original);

            if (traceMovieAudio
                && string.Equals(
                    a: Path.GetFileName(path: original),
                    b: MovieAudioImportTrace.LibraryName,
                    comparisonType: StringComparison.OrdinalIgnoreCase))
            {
                movieLibrary = image;
            }

            Console.WriteLine(value: $"Mapped {original} at 0x{image.BaseAddress:X}");
        }

        var manifestPath = Path.Combine(
            path1: titleDirectory,
            path2: "MicrosoftGame.config");

        var title =
            Title.FromManifest(
                text: File.Exists(path: manifestPath)
                    ? File.ReadAllText(path: manifestPath)
                    : string.Empty);

        var storage = config.DataSubdirectory(name: $"{title.Id:X8}/storage");

        RuntimeState.CurrentTitle = title with
        {
            Storage = storage
        };

        FileSystemModule.Mount(
            letter: 'G',
            root: titleDirectory);

        FileSystemModule.Mount(
            letter: 'T',
            root: config.DataSubdirectory(name: $"{title.Id:X8}/temp"));

        ConsoleConfiguration.Current = console;

        Console.WriteLine(value: $"Console: {ConsoleConfiguration.GetName(model: console)}");
        Console.WriteLine(value: $"Title: {title.Id:X8}; storage: {storage}");

        runtimeBridge?.RegisterImages(images: dependencies.Ordered.Append(element: main));

        using var movieAudio = MovieAudioImportTrace.Begin(
            resolver: dependencies,
            title: main,
            library: movieLibrary);

        foreach (var image in dependencies.Ordered.Append(element: main))
        {
            var report = image.BindImports(
                resolver: ReferenceEquals(
                    objA: image,
                    objB: main)
                && movieAudio is not null
                    ? movieAudio
                    : dependencies,
                policy: policy);

            startup?.RecordBinding(missing: report.Missing.Count);

            PrintReport(
                image: image,
                report: report);
        }

        startup?.Mark(phase: StartupPhase.ImportsBound);

        if (bindOnly)
        {
            Console.WriteLine(value: "Binding completed. No title code executed.");

            startup?.Mark(phase: StartupPhase.BindOnlyComplete);

            return 0;
        }

        CachedComputeArchivePreparation.Prepare(
            titleDirectory: titleDirectory,
            writer: Console.Error);

        EntityMaskArchivePreparation.Prepare(
            titleDirectory: titleDirectory,
            writer: Console.Error);

        ConsoleGraphicsDevice.ConfigureMappedBufferAuthority(
            register: PhysicalPageModule.RegisterGpuWritablePhysicalBacking,
            use: PhysicalPageModule.TryUseMappedBufferBacking);

        ConsoleGraphicsDevice.SetTextureBackingTraceImage(
            imageBase: main.BaseAddress,
            imageBytes: main.Info.SizeOfImage,
            captureMappedBacking: PhysicalPageModule.CaptureMappedBacking,
            describeMappedBacking: PhysicalPageModule.DescribeMappedBacking,
            describeMappedBackingPair: PhysicalPageModule.DescribeTransferBackingPair);

        Console.WriteLine(
            value: "Entering native title code (experimental runtime; unresolved calls may terminate execution).");

        Console.WriteLine(value: "Platform HLE and graphics translation are not yet complete.");

        using var timers = new ConsoleTimers();
        using var handler = new ConsoleInstructionHandler(images: dependencies.Ordered.Append(element: main));

        Console.WriteLine(value: "[launch] Native CPU exception handler installed.");

        using var audioObservation = RuntimePcmObservation.Start();

        startup?.Mark(phase: StartupPhase.EnteringNative);

        var result = threads.RunMain(
            main: main,
            dependencies: dependencies.Ordered);

        startup?.Mark(phase: StartupPhase.NativeReturned);

        Console.WriteLine(value: $"Title entry returned {result} (0x{result:X8}).");

        return unchecked((int)result);
    }

    private static LoadedImage LoadMain(
        string path,
        string cache,
        RuntimeConfig config)
    {
        var prepared = ImagePreparation.Prepare(original: File.ReadAllBytes(path: path));

        if (prepared.Info.IsDll || prepared.Info.EntryRva == 0)
        {
            throw new InvalidDataException(message: "Select an x64 executable with an entry point.");
        }

        Console.WriteLine(value: $"Build: {prepared.OriginalHash}");

        Console.WriteLine(
            value:
            $"[abi] Main image: {prepared.Info.ImportCount} regular import slots; {prepared.Info.DelayImports.Sum(selector: module => module.Entries.Count)} delay import slots.");

        ConsoleGraphicsDevice.Preflight(
            writer: Console.Out,
            reportDirectory: config.CacheSubdirectory(name: $"compatibility/{prepared.OriginalHash}"));

        var main = LoadedImage.Load(
            prepared: prepared,
            directory: cache);

        AudioMixerScheduling.Configure(
            image: main.BaseAddress,
            hash: prepared.OriginalHash);

        Console.WriteLine(value: $"Mapped {path} at 0x{main.BaseAddress:X} (preferred 0x{main.Info.ImageBase:X})");

        return main;
    }

    private static void PrintReport(
        LoadedImage image,
        BindReport report)
    {
        Console.WriteLine(
            value:
            $"Bound {Path.GetFileName(path: image.Path)}: {report.Hle} HLE, {report.Host} host, {report.Title} title, {report.Missing.Count} missing.");

        foreach (var missing in report.Missing)
        {
            Console.WriteLine(value: $"  Missing: {missing.Dll}!{missing.Symbol}");
        }
    }
}
