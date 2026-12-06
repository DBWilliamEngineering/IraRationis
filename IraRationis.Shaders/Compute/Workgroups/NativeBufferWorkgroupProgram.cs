// /*
//  * @file NativeBufferWorkgroupProgram.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Shaders\Compute\Workgroups\NativeBufferWorkgroupProgram.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

/*
 * @file NativeBufferWorkgroupProgram.cs
 * @description Executes admitted native workgroups over caller-owned staging and register images.
 * @author Damon William
 * @date 2026-12-05
 */

namespace IraRationis.Shaders.Compute.Workgroups;

/// <summary>
///     Executes an admitted native integer/buffer workgroup on explicit caller-owned staged data.
///     Reference semantics: full logical wave64 images, zero initial SCC, synthetic descriptor table,
///     deterministic wave/lane ordering. Not an authoritative guest dispatch or a hardware scheduler.
/// </summary>
public sealed class NativeBufferWorkgroupProgram
{
    public const int ScalarWordsPerWave = 128;

    public const int LanesPerWave = 64;

    public const uint DescriptorTableAddress = 0x1000;

    public const int DescriptorTableStride = 32;

    private const int BitsPerWriteMask = sizeof(ulong) * 8;

    private readonly IntegerWorkgroupProgram _program;

    private readonly int _waveCount;

    private NativeBufferWorkgroupProgram(
        IntegerWorkgroupProgram program,
        int vectorRegisters,
        int waveCount)
    {
        _program = program;
        _waveCount = waveCount;
        RegisterWords = checked(waveCount * IntegerWorkgroupWave.RequiredWords(vectorRegisters: vectorRegisters));
    }

    public int RegisterWords
    {
        get;
    }

    public static NativeBufferWorkgroupProgram Compile(
        ReadOnlySpan<byte> code,
        int vectorRegisters,
        int localBytes,
        int waveCount,
        bool allowFiniteFloat32 = false,
        bool allowApproximateFloat32 = false)
    {
        if (waveCount is < 1 or > 16)
        {
            throw new ArgumentOutOfRangeException(paramName: nameof(waveCount));
        }

        return new NativeBufferWorkgroupProgram(
            program: IntegerWorkgroupProgram.Compile(
                code: code,
                vectorRegisters: vectorRegisters,
                localBytes: localBytes,
                allowFiniteFloat32: allowFiniteFloat32,
                allowApproximateFloat32: allowApproximateFloat32),
            vectorRegisters: vectorRegisters,
            waveCount: waveCount);
    }

    // SGPR image [0..127], then register-major VGPRs [register * 64 + lane], per wave.
    // EXEC bits and descriptor-table SGPR values are supplied by the caller. No guessed guest ABI.
    // Caller owns exclusivity for all spans. Publish only after the entire workgroup succeeds.
    public void Execute(
        NativeBufferArena arena,
        Span<uint> words,
        Span<ulong> written,
        ReadOnlySpan<uint> initialRegisters,
        NativeWorkgroupImageTable? images = null)
    {
        ArgumentNullException.ThrowIfNull(argument: arena);

        if (words.Length != arena.WordCount
            || written.Length != arena.WriteMaskCount
            || initialRegisters.Length != RegisterWords)
        {
            throw new ArgumentException(message: "Workgroup staging or entry register extent differs from the plan.");
        }

        images?.RequireDisjointBuffers(
            buffers: arena.Descriptors,
            viewCount: arena.ViewCount);

        var pending = new Dictionary<int, uint>();

        _program.ExecuteReference(
            words: words,
            buffers: arena.Bindings,
            waveCount: _waveCount,
            initialRegisters: initialRegisters,
            descriptors: arena.Descriptors,
            pending: pending,
            images: images);

        written.Clear();

        foreach ((var index, var value) in pending)
        {
            words[index: index] = value;
            written[index: index / BitsPerWriteMask] |= 1UL << (index % BitsPerWriteMask);
        }
    }
}
