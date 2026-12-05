/*
 * @file NativeBufferWorkgroupProgram.cs
 * @description Executes admitted native workgroups over caller-owned staging and register images.
 * @author Damon William
 * @date 2026-12-05
 */

namespace IraRationis.Shaders.Compute.Workgroups;

/// <summary>
/// Executes an admitted native integer/buffer workgroup on explicit caller-owned staged data.
/// Reference semantics: full logical wave64 images, zero initial SCC, synthetic descriptor table,
/// deterministic wave/lane ordering. Not an authoritative guest dispatch or a hardware scheduler.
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

    private NativeBufferWorkgroupProgram(IntegerWorkgroupProgram program, int vectorRegisters, int waveCount)
    {
        _program = program;
        _waveCount = waveCount;
        RegisterWords = checked(waveCount * IntegerWorkgroupWave.RequiredWords(vectorRegisters));
    }

    public int RegisterWords { get; }

    public static NativeBufferWorkgroupProgram Compile(ReadOnlySpan<byte> code, int vectorRegisters, int localBytes,
        int waveCount, bool allowFiniteFloat32 = false, bool allowApproximateFloat32 = false)
    {
        if (waveCount is < 1 or > 16)
        {
            throw new ArgumentOutOfRangeException(nameof(waveCount));
        }

        return new NativeBufferWorkgroupProgram(IntegerWorkgroupProgram.Compile(code, vectorRegisters, localBytes,
                allowFiniteFloat32, allowApproximateFloat32),
            vectorRegisters, waveCount);
    }

    // SGPR image [0..127], then register-major VGPRs [register * 64 + lane], per wave.
    // EXEC bits and descriptor-table SGPR values are supplied by the caller. No guessed guest ABI.
    // Caller owns exclusivity for all spans. Publish only after the entire workgroup succeeds.
    public void Execute(NativeBufferArena arena, Span<uint> words, Span<ulong> written,
        ReadOnlySpan<uint> initialRegisters, NativeWorkgroupImageTable? images = null)
    {
        ArgumentNullException.ThrowIfNull(arena);
        if (words.Length != arena.WordCount || written.Length != arena.WriteMaskCount ||
            initialRegisters.Length != RegisterWords)
        {
            throw new ArgumentException("Workgroup staging or entry register extent differs from the plan.");
        }

        images?.RequireDisjointBuffers(arena.Descriptors, arena.ViewCount);

        var pending = new Dictionary<int, uint>();
        _program.ExecuteReference(words, arena.Bindings, _waveCount, initialRegisters, arena.Descriptors, pending,
            images);

        written.Clear();
        foreach (var (index, value) in pending)
        {
            words[index] = value;
            written[index / BitsPerWriteMask] |= 1UL << (index % BitsPerWriteMask);
        }
    }
}
