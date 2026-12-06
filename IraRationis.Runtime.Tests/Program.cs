// /*
//  * @file Program.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Runtime.Tests\Program.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.Buffers.Binary;
using System.Security.Cryptography;
using IraRationis.Graphics.Device;
using IraRationis.HLE.Audio;
using IraRationis.HLE.Audio.Movie;
using IraRationis.HLE.Input.GameInputModule;
using IraRationis.HLE.Input.Models;
using IraRationis.HLE.Runtime;
using IraRationis.HLE.Runtime.Models;
using IraRationis.Loader.Imports.Models;
using IraRationis.Loader.Instructions;
using IraRationis.Loader.Instructions.Models;
using IraRationis.Loader.Threads;
using IraRationis.PE.Models;
using IraRationis.Runtime.Tests.Contracts;
using IraRationis.Runtime.Tests.Hardware;
using IraRationis.Runtime.Tests.Input;
using IraRationis.Runtime.Tests.Instructions;
using IraRationis.Runtime.Tests.Memory;
using IraRationis.Runtime.Tests.RuntimeBridge;
using IraRationis.Runtime.Tests.RuntimeServices;
using IraRationis.Shaders.Mesh;
using IraRationis.Shaders.Raster;

namespace IraRationis.Runtime.Tests;

internal static class Program
{
    private static int Main(
        string[] args)
    {
        if (args is ["--buffer-store-corpus", var archivePath])
        {
            BufferUavLayoutContracts.Run();

            return BufferStoreCorpus.Run(archivePath: archivePath);
        }

        if (args is ["--native-compute-graph", var graphArchive, var graphReport])
        {
            NativeComputeGraphContracts.Run();

            return NativeComputeGraphCorpus.Run(
                archivePath: graphArchive,
                reportPath: graphReport);
        }

        if (args is ["--native-pixel-capture", var nativePixelPath])
        {
            const int maximumContainerBytes = 16 * 1024 * 1024;
            const string loweringFlag = "IRX_ENABLE_EXPERIMENTAL_NATIVE_PIXEL_LOWERING";

            using var input = new FileStream(
                path: nativePixelPath,
                mode: FileMode.Open,
                access: FileAccess.Read,
                share: FileShare.Read);

            if (input.Length is <= 0 or > maximumContainerBytes)
            {
                throw new InvalidDataException(message: "Native pixel capture exceeds the replay budget.");
            }

            var bytes = new byte[(int)input.Length];
            input.ReadExactly(buffer: bytes);
            var identity = Convert.ToHexString(inArray: SHA256.HashData(source: bytes));
            var previous = Environment.GetEnvironmentVariable(variable: loweringFlag);

            try
            {
                Environment.SetEnvironmentVariable(
                    variable: loweringFlag,
                    value: "1");

                var translated = NativeStraightLinePixelCompiler.FindOrTranslate(
                    identity: identity,
                    containerBytes: bytes);

                if (translated is null)
                {
                    Console.Error.WriteLine(value: $"Native pixel capture refused: {identity}.");

                    return 1;
                }

                Console.WriteLine(
                    value: $"Native pixel capture lowered: {identity}; channels={translated.ColorChannels}; "
                    + $"HLSL characters={translated.PixelSource.Length}; CPU only; GPU equivalence unverified.");

                return 0;
            }
            finally
            {
                Environment.SetEnvironmentVariable(
                    variable: loweringFlag,
                    value: previous);
            }
        }

        if (args is ["--srgb-texture-strip-capture", var vertex, var pixel, var root])
        {
            var translated = SrgbTextureStripCompiler.Translate(
                vertex: File.ReadAllBytes(path: vertex),
                pixel: File.ReadAllBytes(path: pixel),
                root: File.ReadAllBytes(path: root));

            Console.WriteLine(
                value:
                $"Captured sRGB texture-strip contract accepted: VS source={translated.VertexSource.Length}; PS source={translated.PixelSource.Length} (CPU only).");

            return 0;
        }

        if (args is ["--planar-color-only"])
        {
            TestPlanarColor();

            return 0;
        }

        if (args is ["--runtime-bridge-only"])
        {
            TestRuntimeServices();

            Console.WriteLine(value: "Runtime bridge diagnostic contracts passed.");

            return 0;
        }

        if (args.Length != 0)
        {
            Console.Error.WriteLine(
                value: "Usage: IraRationis.Runtime.Tests [--runtime-bridge-only | --planar-color-only | "
                + "--native-pixel-capture <path> | --buffer-store-corpus <launch.zip> | "
                + "--native-compute-graph <launch.zip> <report.tsv>]");

            return 2;
        }

        BufferUavLayoutContracts.Run();

        ComputeBindingContracts.Run();

        NativeComputeGraphContracts.Run();

        TestInstructions();

        TestSse4A();

        TestTlsPatching();

        TestRuntime();

        TestHostPolicy();

        FoundationTests.Run();

        ShaderArchiveIndexContracts.Run();

        HardwareCapabilityTests.Run();

        GraphicsCapabilityTests.Run();

        CachedPipelineDescriptorContracts.Run();

        CachedPipelineStateContracts.Run();

        TestPlanarColor();

        InstructionEmulationOptionsTests.Run();

        TestRuntimeServices();

        MappedViewIndexTests.Run();

        PhysicalPageTests.Run();

        DirectStorageBcPackTests.Run();

        InteropTests.Run();

        var image = (nuint)0x10000000;

        Require(
            condition: AudioMixerScheduling.Matches(
                image: image,
                wrapper: image + 0x2215EA0,
                entry: image + 0x5C60800),
            test: "Audio mixer thunk");

        Require(
            condition: AudioMixerScheduling.Matches(
                image: image,
                wrapper: image + 0x2215EA0,
                entry: image + 0x1E95040),
            test: "Audio mixer direct entry");

        Require(
            condition: !AudioMixerScheduling.Matches(
                image: image,
                wrapper: image + 0x2215EA0,
                entry: image + 0x5B94C00)
            && !AudioMixerScheduling.Matches(
                image: image,
                wrapper: image + 0x2215EA1,
                entry: image + 0x5C60800)
            && !AudioMixerScheduling.Matches(
                image: image,
                wrapper: image - 1,
                entry: image + 0x5C60800)
            && !AudioMixerScheduling.Matches(
                image: 0,
                wrapper: 0x2215EA0,
                entry: 0x5C60800),
            test: "Audio mixer unrelated thread rejection");

        Require(
            condition: AudioMixerScheduling.MatchesMovie(
                image: image,
                wrapper: image + 0x2215EA0,
                entry: image + 0x442FA80)
            && !AudioMixerScheduling.MatchesMovie(
                image: image,
                wrapper: image + 0x2215EA0,
                entry: image + 0x1E95040)
            && !AudioMixerScheduling.MatchesMovie(
                image: image,
                wrapper: image + 0x2215EA1,
                entry: image + 0x442FA80)
            && !AudioMixerScheduling.MatchesMovie(
                image: image,
                wrapper: image + 0x442FA80,
                entry: image + 0x442FA80),
            test: "Movie scheduling requires the exact title wrapper and worker");

        const ulong preferredImage = 0x140000000;
        var endpointThunk = image + (nuint)(0x1443ADC30 - preferredImage);
        var endpointEntry = image + (nuint)(0x1443ADC40 - preferredImage);

        Require(
            condition: AudioMixerScheduling.MatchesEndpointWorker(
                image: image,
                wrapper: image + 0x2215EA0,
                entry: endpointThunk)
            && AudioMixerScheduling.MatchesEndpointWorker(
                image: image,
                wrapper: image + 0x2215EA0,
                entry: endpointEntry)
            && !AudioMixerScheduling.MatchesEndpointWorker(
                image: image,
                wrapper: image + 0x2215EA1,
                entry: endpointEntry)
            && !AudioMixerScheduling.MatchesEndpointWorker(
                image: image,
                wrapper: image + 0x2215EA0,
                entry: image + 0x443ADC40),
            test: "Spatial output worker address rebasing and unrelated thread rejection");

        const string movieLibraryHash = "CB71456919AADA87FDDAFC44A27B8733AA827DE4DA58516E9381323EF70DA331";

        Require(
            condition: MovieAudioImportTrace.MatchesProfile(
                titleHash: AudioMixerScheduling.ObservedBuild,
                libraryHash: movieLibraryHash)
            && !MovieAudioImportTrace.MatchesProfile(
                titleHash: string.Empty,
                libraryHash: movieLibraryHash)
            && !MovieAudioImportTrace.MatchesProfile(
                titleHash: AudioMixerScheduling.ObservedBuild,
                libraryHash: movieLibraryHash[..16]),
            test: "Movie audio tracing requires both complete fingerprints");

        Console.WriteLine(value: "Audio worker identity and movie audio trace profile contracts passed (CPU only).");

        GameInputModule.VerifyLayouts();

        Require(
            condition: GameInputModule
                .ConvertPad(
                    buttons: 0x1014,
                    leftTrigger: 255,
                    rightTrigger: 0,
                    leftX: short.MinValue,
                    leftY: short.MaxValue,
                    rightX: 0,
                    rightY: 0)
            == new GameInputPadState(
                Buttons: 0x105,
                LeftTrigger: 1,
                RightTrigger: 0,
                LeftX: -1,
                LeftY: 1,
                RightX: 0,
                RightY: 0),
            test: "GameInput pad conversion");

        Require(
            condition: new HleRegistry(modules: [GameInputModule.Create()]).Lookup(
                dll: "GameInput.dll",
                symbol: "#1") is not null,
            test: "GameInput ordinal");

        Console.WriteLine(value: "Runtime component tests passed.");

        return 0;
    }

    private static void TestPlanarColor()
    {
        PlanarColorShaderCompiler.VerifyAuthoredContracts();

        _ = SrgbTextureStripCompiler.VerifyAuthoredContracts();

        TextureStripDepthPolicyTests.Run();

        HostTextureViewFormatTests.Run();
        PipelineStateIdentityTests.Run();
        Rdna2EntryPreludeTests.Run();
        StencilMaskedDilationTests.Run();
        WaveMipReductionTests.Run();
        RawBufferCoalescingContracts.Run();
        SparseColorOutputLayoutTests.Run();
        DecorationMaterialFamilyContracts.Run();
        DecorationBlendContracts.Run();
        DecorationNormalContracts.Run();
        MeshletBuffer.VerifyContract();
        MeshStencilProjection.VerifyContract();

        Console.WriteLine(value: "Planar color shader and resource contracts passed (CPU only).");
    }

    private static void TestRuntimeServices()
    {
        InputDiagnosticReportTests.Run();

        RuntimeBridgeDiagnosticsTests.Run();

        RuntimeBridgeQueryTraceTests.Run();

        HostRuntimeAsyncServiceTests.Run();

        RuntimeServiceRoutingPolicyTests.Run();

        LocalUserServiceTests.Run();

        PersistentLocalStorageServiceTests.Run();
    }

    private static void TestInstructions()
    {
        Check(
            code: [0x0F, 0x01, 0xFC],
            expected: new ConsoleInstruction(
                Kind: ConsoleInstructionKind.Clzero,
                Length: 3));

        Check(
            code: [0x0F, 0x01, 0xFC, 0x48, 0x83, 0xC0, 0x40, 0x4C, 0x39, 0xD0, 0x72, 0xF4],
            expected: new ConsoleInstruction(
                Kind: ConsoleInstructionKind.ClzeroLoop,
                Length: 12,
                Destination: 10));

        Check(
            code: [0x0F, 0x01, 0xFC, 0x48, 0x83, 0xC0, 0x40, 0x48, 0x39, 0xD0, 0x72, 0xF4],
            expected: new ConsoleInstruction(
                Kind: ConsoleInstructionKind.ClzeroLoop,
                Length: 12,
                Destination: 2));

        Check(
            code: [0x67, 0x0F, 0x01, 0xFC, 0x48, 0x83, 0xC0, 0x40, 0x48, 0x39, 0xD0, 0x72, 0xF4],
            expected: new ConsoleInstruction(
                Kind: ConsoleInstructionKind.Clzero,
                Length: 4));

        Check(
            code: [0x0F, 0x01, 0xFD],
            expected: new ConsoleInstruction(
                Kind: ConsoleInstructionKind.Rdpru,
                Length: 3));

        Check(
            code: [0x0F, 0x01, 0xFA],
            expected: new ConsoleInstruction(
                Kind: ConsoleInstructionKind.Monitorx,
                Length: 3));

        Check(
            code: [0x0F, 0x01, 0xFB],
            expected: new ConsoleInstruction(
                Kind: ConsoleInstructionKind.Mwaitx,
                Length: 3));

        Check(
            code: [0x0F, 0x0B],
            expected: new ConsoleInstruction(
                Kind: ConsoleInstructionKind.Ud2,
                Length: 2));

        Check(
            code: [0x66, 0x0F, 0xAE, 0x30],
            expected: new ConsoleInstruction(
                Kind: ConsoleInstructionKind.Clwb,
                Length: 4));

        Check(
            code: [0x66, 0x0F, 0xAE, 0x71, 0x40],
            expected: new ConsoleInstruction(
                Kind: ConsoleInstructionKind.Clwb,
                Length: 5));

        Check(
            code: [0x66, 0x0F, 0xAE, 0x74, 0x24, 0x08],
            expected: new ConsoleInstruction(
                Kind: ConsoleInstructionKind.Clwb,
                Length: 6));

        Check(
            code: [0x66, 0x0F, 0xAE, 0x35, 1, 2, 3, 4],
            expected: new ConsoleInstruction(
                Kind: ConsoleInstructionKind.Clwb,
                Length: 8));

        Check(
            code: [0x66, 0x41, 0x0F, 0xAE, 0x30],
            expected: new ConsoleInstruction(
                Kind: ConsoleInstructionKind.Clwb,
                Length: 5));

        Check(
            code: [0xF3, 0x0F, 0xC7, 0xF8],
            expected: new ConsoleInstruction(
                Kind: ConsoleInstructionKind.Rdpid,
                Length: 4));

        Check(
            code: [0xF3, 0x41, 0x0F, 0xC7, 0xF9],
            expected: new ConsoleInstruction(
                Kind: ConsoleInstructionKind.Rdpid,
                Length: 5,
                Destination: 9));

        Check(
            code: [0xF2, 0x0F, 0x78, 0xC1, 0x08, 0x10],
            expected: new ConsoleInstruction(
                Kind: ConsoleInstructionKind.Insertq,
                Length: 6,
                Destination: 0,
                Source: 1,
                RegisterField: false,
                FieldLength: 8,
                FieldIndex: 16));

        Check(
            code: [0xF2, 0x45, 0x0F, 0x79, 0xC1],
            expected: new ConsoleInstruction(
                Kind: ConsoleInstructionKind.Insertq,
                Length: 5,
                Destination: 8,
                Source: 9,
                RegisterField: true));

        Check(
            code: [0x66, 0x0F, 0x78, 0xC2, 0x04, 0x08],
            expected: new ConsoleInstruction(
                Kind: ConsoleInstructionKind.Extrq,
                Length: 6,
                Destination: 2,
                Source: null,
                RegisterField: false,
                FieldLength: 4,
                FieldIndex: 8));

        Check(
            code: [0x66, 0x0F, 0x79, 0xCA],
            expected: new ConsoleInstruction(
                Kind: ConsoleInstructionKind.Extrq,
                Length: 4,
                Destination: 1,
                Source: 2));

        Check(
            code: [0xF2, 0x0F, 0x78, 0xC1, 0x08],
            expected: null);

        Check(
            code: [0x0F, 0x78, 0xC1, 0x08, 0x10],
            expected: null);

        Check(
            code: [0x66, 0x0F, 0xAE, 0x38],
            expected: null);

        Check(
            code: [0x0F, 0xAE, 0x30],
            expected: null);

        Check(
            code: [0x48, 0x8B, 0x01],
            expected: null);

        Check(
            code: [0x66, 0x0F, 0xAE, 0x74, 0x24],
            expected: null);

        Check(
            code: [0x0F],
            expected: null);

        Check(
            code: [0xF2, 0xF3, 0x0F, 0x78, 0xC1, 0x10, 0x10],
            expected: null);

        Check(
            code: [0x41, 0xF2, 0x0F, 0x78, 0xC1, 0x10, 0x10],
            expected: new ConsoleInstruction(
                Kind: ConsoleInstructionKind.Insertq,
                Length: 7,
                Destination: 0,
                Source: 1,
                RegisterField: false,
                FieldLength: 16,
                FieldIndex: 16));
    }

    private static void TestSse4A()
    {
        Require(
            condition: ConsoleInstructionDecoder.ExtractQuadword(
                value: 0x123456789ABCDEF0UL,
                length: 8,
                index: 16)
            == 0xBC,
            test: "EXTRQ");

        Require(
            condition: ConsoleInstructionDecoder.ExtractQuadword(
                value: 0x123456789ABCDEF0UL,
                length: 0,
                index: 0)
            == 0x123456789ABCDEF0UL,
            test: "EXTRQ 64");

        Require(
            condition: ConsoleInstructionDecoder.ExtractQuadword(
                value: 0x8000000000000000UL,
                length: 1,
                index: 63)
            == 1,
            test: "EXTRQ high bit");

        Require(
            condition: ConsoleInstructionDecoder.InsertQuadword(
                destination: ulong.MaxValue,
                source: 0xAB,
                length: 8,
                index: 8)
            == 0xFFFFFFFFFFFFABFFUL,
            test: "INSERTQ");

        Require(
            condition: ConsoleInstructionDecoder.InsertQuadword(
                destination: 0,
                source: 0x1FF,
                length: 4,
                index: 60)
            == 0xF000000000000000UL,
            test: "INSERTQ high field");

        Require(
            condition: ConsoleInstructionDecoder.InsertQuadword(
                destination: 0x1111,
                source: 0xDEADBEEF00000000UL,
                length: 0,
                index: 0)
            == 0xDEADBEEF00000000UL,
            test: "INSERTQ 64");
    }

    private static void TestTlsPatching()
    {
        var code = new byte[] { 0x65, 0x48, 0x8B, 0x04, 0x25, 0x58, 0, 0, 0, 0xC3 };

        var count = TlsRedirector.PatchLoads(
            code: code,
            address: 0x1000,
            thunks: 0x2000);

        Require(
            condition: count == 1 && code[0] == 0xE8,
            test: "TLS patch opcode");

        Require(
            condition: BinaryPrimitives.ReadInt32LittleEndian(
                source: code.AsSpan(
                    start: 1,
                    length: 4))
            == 0xFFB,
            test: "TLS call displacement");

        Require(
            condition: code
                .AsSpan(
                    start: 5,
                    length: 4)
                .SequenceEqual(other: new byte[] { 0x0F, 0x1F, 0x40, 0 }),
            test: "TLS padding");

        var r12 = new byte[] { 0x65, 0x4C, 0x8B, 0x24, 0x25, 0x58, 0, 0, 0 };

        Require(
            condition: TlsRedirector.PatchLoads(
                code: r12,
                address: 0x1000,
                thunks: 0x2000)
            == 1,
            test: "TLS r12 patch");

        Require(
            condition: BinaryPrimitives.ReadInt32LittleEndian(
                source: r12.AsSpan(
                    start: 1,
                    length: 4))
            == 0x117B,
            test: "TLS r12 displacement");

        var rsp = new byte[] { 0x65, 0x48, 0x8B, 0x24, 0x25, 0x58, 0, 0, 0 };

        Require(
            condition: TlsRedirector.PatchLoads(
                code: rsp,
                address: 0x1000,
                thunks: 0x2000)
            == 0,
            test: "Do not patch RSP");
    }

    private static void TestRuntime()
    {
        const string manifest =
            "\uFEFF<?xml version=\"1.0\"?><Game configVersion=\"1\"><!-- <TitleId>00000000</TitleId> --><Identity Name=\"x\"/><TitleId>639AA8DD</TitleId><![CDATA[<TitleId>1</TitleId>]]><StoreId>9&amp;C</StoreId><Other><SizeMB>7</SizeMB></Other><PersistentLocalStorage><SizeMB>1024</SizeMB></PersistentLocalStorage></Game>";

        var title = Title.FromManifest(text: manifest);

        Require(
            condition: title.Id == 0x639AA8DD && title.StorageBytes == 1024UL << 20 && title.StoreId == "9&C",
            test: "Manifest");

        Require(
            condition: Title.FromManifest(text: string.Empty) == Title.Empty,
            test: "Empty manifest");

        Require(
            condition: ConsoleConfiguration.GetTitleMemory(model: ConsoleModel.SeriesX) == (10UL << 30, 7UL << 29),
            test: "Series X memory");

        Require(
            condition: ConsoleConfiguration.GetTitleMemory(model: ConsoleModel.SeriesS) == (0UL, 7776UL << 20),
            test: "Series S memory");

        RuntimeState.SetMainImage(address: 0x1000);

        RuntimeState.SetImagePath(
            address: 0x1000,
            path: "test.exe");

        Require(
            condition: RuntimeState.MainImage == 0x1000 && RuntimeState.FindImage(file: "TEST.EXE") == 0x1000,
            test: "Runtime image state");

        RuntimeState.ForgetImage(address: 0x1000);

        Require(
            condition: RuntimeState.FindImage(file: "TEST.EXE") is null,
            test: "Forget image");
    }

    private static void TestHostPolicy()
    {
        var registry = new HleRegistry(
            modules:
            [
                new HleModule(
                    Name: "test",
                    Dlls: ["api-ms-win-core-libraryloader-*"],
                    Exports:
                    [
                        new HleExport(
                            Name: "Probe",
                            Address: 0x1234)
                    ])
            ]);

        var host = new HostPolicy();

        var resolver = new HleResolver(
            registry: registry,
            host: new HostPolicy(allow: []));

        Require(
            condition: host.Allows(dll: "KERNEL32.DLL") && !host.Allows(dll: "xmem.dll"),
            test: "Host policy");

        var custom = new HostPolicy(allow: ["exact.dll", "api-ms-win-core-test-*"]);

        Require(
            condition: custom.Allows(dll: "EXACT.DLL")
            && custom.Allows(dll: "API-MS-WIN-CORE-TEST-L1-1-0.DLL")
            && !custom.Allows(dll: "exact.dll.extra")
            && !custom.Allows(dll: "kernel32.dll"),
            test: "Host policy exact names and module families");

        if (OperatingSystem.IsWindows())
        {
            var processId = new ImportSymbol(
                Name: "GetCurrentProcessId",
                HintOrOrdinal: 0);

            var address = host.Resolve(
                dll: "kernel32.dll",
                symbol: processId);

            Require(
                condition: address is > 0
                && host.Resolve(
                    dll: "KERNEL32.DLL",
                    symbol: processId)
                == address,
                test: "Host named export resolution and case-insensitive module reuse");

            Require(
                condition: host.Resolve(
                    dll: "kernel32.dll",
                    symbol: new ImportSymbol(
                        Name: "getcurrentprocessid",
                        HintOrOrdinal: 0)) is null,
                test: "Host export names remain case-sensitive");

            var wildcard = new HostPolicy(allow: ["*"]);

            Require(
                condition: wildcard.Resolve(
                    dll: "..\\kernel32.dll",
                    symbol: processId) is null
                && wildcard.Resolve(
                    dll: "kernel32.dll\0extra",
                    symbol: processId) is null
                && wildcard.Resolve(
                    dll: "kernel32.dll",
                    symbol: new ImportSymbol(
                        Name: "GetCurrentProcessId\0extra",
                        HintOrOrdinal: 0)) is null,
                test: "Host loader rejects path syntax and embedded null characters under a wildcard policy");
        }

        Require(
            condition: registry.Lookup(
                dll: "API-MS-WIN-CORE-LIBRARYLOADER-L1-2-0.DLL",
                symbol: "Probe")
            == 0x1234,
            test: "Registry wildcard");

        Require(
            condition: registry.Lookup(
                dll: "API-MS-WIN-CORE-LIBRARYLOADER-L1-2-0.DLL",
                symbol: "probe") is null,
            test: "Export name case");

        Require(
            condition: resolver.Resolve(
                dll: "api-ms-win-core-libraryloader-l1-2-0.dll",
                symbol: new ImportSymbol(
                    Name: "Probe",
                    HintOrOrdinal: 0))
            == new ImportResolution(
                Address: 0x1234,
                Provenance: ImportProvenance.Hle),
            test: "HLE resolver");

        Require(
            condition: resolver.Resolve(
                dll: "xmem.dll",
                symbol: new ImportSymbol(
                    Name: "Unknown",
                    HintOrOrdinal: 0)) is null,
            test: "Missing import");
    }

    private static void Check(
        ReadOnlySpan<byte> code,
        ConsoleInstruction? expected)
    {
        Require(
            condition: ConsoleInstructionDecoder.Decode(code: code) == expected,
            test: $"Decode {Convert.ToHexString(bytes: code)}");
    }

    private static void Require(
        bool condition,
        string test)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message: $"Failed: {test}");
        }
    }
}
