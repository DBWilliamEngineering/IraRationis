// /*
// * @file ExceptionHandler.cpp
// * @path D:\Projects\Emulator\IraRationis\IraRationis.Native\ExceptionHandler.cpp
// * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
// * @author Damon William
// * @date 12-06-2026::16:12:40
// */

#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <Windows.h>
#include <intrin.h>
#include <cstring>
#include <atomic>
#include "InstructionDecoder.h"
#include "InstructionFetchWindow.h"
#include "HandlerThreadGate.h"
#include "ClzeroBatch.h"
#include "AdjacentClzeroBatch.h"
#include "ImageRangeIndex.h"
#include "InstructionHandlerOptions.h"
#include "Memory/CacheLineMemoryQuery.h"
#include "Memory/WritableCacheLineProbeResult.h"
#include "Memory/GuardedPublication.h"
#include "Memory/GuardedBufferPublication.h"

namespace
{
    struct ImageRange
    {
        ULONG_PTR start;
        ULONG_PTR end;
    };

    constexpr unsigned MaxRanges = 256;
    ImageRange ranges[MaxRanges]{};
    unsigned rangeCount = 0;
    PVOID registration = nullptr;
    static_assert(std::atomic<bool>::is_always_lock_free);
    std::atomic<bool> active{false};
    irx::ImageRangeIndex<ImageRange, MaxRanges> imageIndex;
    volatile LONG breakpointReports = 0;
    volatile LONG accessViolationReports = 0;
    auto batchClzero = false;
    auto profileInstructions = false;
    auto useResidentPageQueries = false;
    ULONG_PTR systemPageSize = 0;
    // R07: the guest thread can have a null compiler TLS vector (GS:[58]).
    // Never access static TLS from the process-wide exception callback.
    irx::HandlerThreadGate<> handlerGate;
    constexpr auto kindCount = static_cast<unsigned>(irx::Kind::Ud2) + 1;
    static_assert(std::atomic<std::uint64_t>::is_always_lock_free);

    struct InstructionProfile
    {
        std::atomic<std::uint64_t> count{};
        std::atomic<std::uint64_t> zeroedLines{};
        std::atomic<std::uint64_t> instructionQueries{};
        std::atomic<std::uint64_t> destinationQueries{};
        std::atomic<std::uint64_t> residentQueries{};
        std::atomic<std::uint64_t> residentHits{};
        std::atomic<std::uint64_t> batchRuns{};
        std::atomic<std::uint64_t> batchedLines{};
        std::atomic<std::uint64_t> adjacentBatchRuns{};
    };

    InstructionProfile instructionProfiles[kindCount]{};
    volatile LONG refusedReports = 0;
    volatile LONG guardReports = 0;

    ULONG_PTR QueryInstructionRegionEnd(ULONG_PTR address, irx::MemoryAccessStatistics* stats) noexcept
    {
        // Opt-in only. A fresh resident-page query authorizes one decode window,
        // never a region or a cached permission. Only adjacent-loop discovery
        // needs a separate region query; ordinary instruction fetches do not.
        if (useResidentPageQueries && irx::FitsInstructionFetchWindow(address, systemPageSize))
        {
            PSAPI_WORKING_SET_EX_INFORMATION information{};
            information.VirtualAddress = reinterpret_cast<void*>(address);
            if (stats)
            {
                ++stats->residentPageQueries;
            }
            const auto succeeded = K32QueryWorkingSetEx(GetCurrentProcess(), &information,
                                                        static_cast<DWORD>(sizeof(information))) != FALSE;
            const auto attributes = information.VirtualAttributes;
            if (succeeded && attributes.Valid && irx::CanUseResidentInstructionPage(
                attributes.Bad != 0, static_cast<std::uint32_t>(attributes.Win32Protection)))
            {
                if (stats)
                {
                    ++stats->residentPageHits;
                }
                return address + irx::InstructionFetchBytes;
            }
        }
        return irx::QueryAccessibleRegionEnd(address, false, nullptr,
                                             stats ? &stats->instructionRegionQueries : nullptr);
    }

    void AppendText(char*& cursor, const char* value) noexcept
    {
        while (*value)
        {
            *cursor++ = *value++;
        }
    }

    void AppendHex(char*& cursor, ULONG64 value) noexcept
    {
        constexpr char digits[] = "0123456789ABCDEF";
        AppendText(cursor, "0x");
        for (auto shift = 60; shift >= 0; shift -= 4)
        {
            *cursor++ = digits[(value >> shift) & 0xf];
        }
    }

    void WriteDiagnostic(const char* message, DWORD length) noexcept
    {
        const auto saved = GetLastError();
        const auto standardError = GetStdHandle(STD_ERROR_HANDLE);
        if (standardError && standardError != INVALID_HANDLE_VALUE)
        {
            DWORD written = 0;
            WriteFile(standardError, message, length, &written, nullptr);
        }
        SetLastError(saved);
    }

    const char* KindName(const irx::Kind kind) noexcept
    {
        switch (kind)
        {
        case irx::Kind::Clwb: return "CLWB";
        case irx::Kind::Clzero: return "CLZERO";
        case irx::Kind::ClzeroLoop: return "CLZERO_LOOP";
        case irx::Kind::Rdpru: return "RDPRU";
        case irx::Kind::Monitorx: return "MONITORX";
        case irx::Kind::Mwaitx: return "MWAITX";
        case irx::Kind::Rdpid: return "RDPID";
        case irx::Kind::Extrq: return "EXTRQ";
        case irx::Kind::Insertq: return "INSERTQ";
        default: return "UNKNOWN";
        }
    }

    void ReportInstruction(irx::Kind kind, ULONG_PTR rip, const irx::MemoryAccessStatistics& stats,
                           ULONG64 lines = 0, bool batched = false, bool adjacent = false) noexcept
    {
        if (!profileInstructions)
        {
            return;
        }
        auto& profile = instructionProfiles[static_cast<unsigned>(kind)];
        constexpr auto order = std::memory_order_relaxed;
        // Avoid locked read-modify-write operations for counters this opcode
        // did not change. Process-wide counters remain approximate snapshots.
        const auto accumulate = [](std::atomic<std::uint64_t>& counter, std::uint64_t value) noexcept
        {
            if (value != 0)
            {
                counter.fetch_add(value, std::memory_order_relaxed);
            }
        };
        accumulate(profile.zeroedLines, lines);
        accumulate(profile.instructionQueries, stats.instructionRegionQueries);
        accumulate(profile.destinationQueries, stats.destinationRegionQueries);
        accumulate(profile.residentQueries, stats.residentPageQueries);
        accumulate(profile.residentHits, stats.residentPageHits);
        if (batched)
        {
            profile.batchRuns.fetch_add(1, order);
            profile.batchedLines.fetch_add(lines, order);
            if (adjacent)
            {
                profile.adjacentBatchRuns.fetch_add(1, order);
            }
        }
        const auto count = profile.count.fetch_add(1, order) + 1;
        // Process-wide per-opcode counters; sampled, approximate concurrent snapshot.
        if (count != 1 && (count < 1024 || (count & count - 1) != 0))
        {
            return;
        }
        char message[640]{};
        char* cursor = message;
        AppendText(cursor, "[performance] IRX-R28-VEH: kind=");
        AppendText(cursor, KindName(kind));
        AppendText(cursor, " tid=");
        AppendHex(cursor, GetCurrentThreadId());
        AppendText(cursor, " handled=");
        AppendHex(cursor, count);
        AppendText(cursor, " zeroedLines=");
        AppendHex(cursor, profile.zeroedLines.load(order));
        AppendText(cursor, " regionQueries=");
        AppendHex(cursor, profile.instructionQueries.load(order) +
                  profile.destinationQueries.load(order));
        AppendText(cursor, " instructionQueries=");
        AppendHex(cursor, profile.instructionQueries.load(order));
        AppendText(cursor, " destinationQueries=");
        AppendHex(cursor, profile.destinationQueries.load(order));
        AppendText(cursor, " residentQueries=");
        AppendHex(cursor, profile.residentQueries.load(order));
        AppendText(cursor, " residentHits=");
        AppendHex(cursor, profile.residentHits.load(order));
        AppendText(cursor, " batchRuns=");
        AppendHex(cursor, profile.batchRuns.load(order));
        AppendText(cursor, " batchedLines=");
        AppendHex(cursor, profile.batchedLines.load(order));
        AppendText(cursor, " adjacentBatchRuns=");
        AppendHex(cursor, profile.adjacentBatchRuns.load(order));
        AppendText(cursor, " rip=");
        AppendHex(cursor, rip);
        for (unsigned i = 0; i < rangeCount; ++i)
        {
            if (rip >= ranges[i].start && rip < ranges[i].end)
            {
                AppendText(cursor, " rva=");
                AppendHex(cursor, rip - ranges[i].start);
                break;
            }
        }
        AppendText(cursor, " scope=process\r\n");
        WriteDiagnostic(message, static_cast<DWORD>(cursor - message));
    }

    bool Enabled(const wchar_t* name) noexcept
    {
        wchar_t value[4]{};
        return GetEnvironmentVariableW(name, value, 4) == 1 && value[0] == L'1';
    }

    LONG Emulate(CONTEXT& ctx) noexcept
    {
        // Handle is the only caller and has already admitted this exact RIP
        // against the immutable guest image index before entering the guard.
        const auto rip = static_cast<ULONG_PTR>(ctx.Rip);
        // Local counters never require a compiler TLS access. Permission checks
        // remain fresh for every emulated memory access.
        irx::MemoryAccessStatistics stats{};
        auto* profile = profileInstructions ? &stats : nullptr;
        const auto end = QueryInstructionRegionEnd(rip, profile);
        if (end <= rip)
        {
            return EXCEPTION_CONTINUE_SEARCH;
        }
        const auto size = end - rip < irx::InstructionFetchBytes ? end - rip : irx::InstructionFetchBytes;
        const auto code = reinterpret_cast<const std::uint8_t*>(rip);
        const auto instruction = irx::Decode(code, size);
        if (instruction.kind == irx::Kind::Unknown || instruction.kind == irx::Kind::Ud2)
        {
            return EXCEPTION_CONTINUE_SEARCH;
        }
        DWORD64* registers[] = {
            &ctx.Rax, &ctx.Rcx, &ctx.Rdx, &ctx.Rbx, &ctx.Rsp, &ctx.Rbp, &ctx.Rsi, &ctx.Rdi, &ctx.R8, &ctx.R9, &ctx.R10,
            &ctx.R11, &ctx.R12, &ctx.R13, &ctx.R14, &ctx.R15
        };
        auto* xmm = ctx.FltSave.XmmRegisters;
        switch (instruction.kind)
        {
        case irx::Kind::Clwb:
        case irx::Kind::Monitorx:
            break;
        case irx::Kind::Mwaitx:
            _mm_pause();
            break;
        case irx::Kind::Clzero:
        case irx::Kind::ClzeroLoop:
            {
                const auto address = instruction.address32 ? ctx.Rax & UINT32_MAX : ctx.Rax;
                const auto line = static_cast<ULONG_PTR>(address) & ~static_cast<ULONG_PTR>(63);
                auto ordinaryPrivate = false;
                if (line > UINTPTR_MAX - 64)
                {
                    return EXCEPTION_CONTINUE_SEARCH;
                }
                const bool batchCandidate = batchClzero && instruction.kind == irx::Kind::ClzeroLoop &&
                    instruction.length == 12 && instruction.destination != 0 && instruction.destination < 16 &&
                    (ctx.EFlags & 0x100) == 0;
                const auto writableEnd = irx::QueryWritableCacheLine(line, systemPageSize,
                                                                     useResidentPageQueries && !batchCandidate,
                                                                     &ordinaryPrivate,
                                                                     profile);
                if (writableEnd < line + 64)
                {
                    return EXCEPTION_CONTINUE_SEARCH;
                }
                ULONG64 lines = 1;
                irx::AdjacentClzeroBatch adjacent{};
                // Only the exact prefix-free CLZERO; ADD RAX,64; CMP RAX,reg; JB loop.
                // Private ordinary RW memory only. No batching across mapping boundaries.
                // Leave ADD/CMP/JB to the CPU for the last iteration, preserving its flags.
                if (batchCandidate && ordinaryPrivate)
                {
                    const auto limit = *registers[instruction.destination];
                    lines = irx::ClzeroBatchCount(address, limit, writableEnd);
                    if (lines == 0)
                    {
                        return EXCEPTION_CONTINUE_SEARCH;
                    }

                    if (address == line && limit > line && limit - line == lines * irx::AdjacentClzeroBatch::lineBytes)
                    {
                        for (unsigned registerIndex = 0; registerIndex < irx::AdjacentClzeroBatch::registerCount;
                             ++registerIndex)
                        {
                            adjacent.registerValues[registerIndex] = *registers[registerIndex];
                        }
                        adjacent.endAddress = limit;
                        const auto maximumLines = irx::ClzeroBatchCount(line, writableEnd, writableEnd);
                        const auto maximumEnd = line + maximumLines * irx::AdjacentClzeroBatch::lineBytes;
                        // Fetch validation may cover only the initial decode window.
                        // Obtain fresh region authority before examining adjacent loops.
                        const auto lookaheadEnd = useResidentPageQueries
                                                      ? irx::QueryAccessibleRegionEnd(rip, false, nullptr,
                                                          profile ? &profile->instructionRegionQueries : nullptr)
                                                      : end;
                        if (lookaheadEnd > rip)
                        {
                            adjacent.Extend(code, lookaheadEnd - rip, writableEnd, maximumEnd);
                        }
                        lines = (adjacent.endAddress - line) / irx::AdjacentClzeroBatch::lineBytes;
                    }

                    // Preserve the original instruction sequence if it overlaps the zeroed range.
                    const auto bytes = lines * 64;
                    if (line < rip + adjacent.lastLoopOffset + instruction.length && rip < line + bytes)
                    {
                        lines = 1;
                        adjacent.changedRegisters = 0;
                        adjacent.lastLoopOffset = 0;
                    }
                }
                std::memset(reinterpret_cast<void*>(line), 0, static_cast<size_t>(lines * 64));
                if (lines > 1)
                {
                    ctx.Rax += (lines - 1) * 64;

                    for (unsigned registerIndex = 0; adjacent.changedRegisters != 0 &&
                         registerIndex < irx::AdjacentClzeroBatch::registerCount; ++registerIndex)
                    {
                        if ((adjacent.changedRegisters & (1U << registerIndex)) != 0)
                        {
                            *registers[registerIndex] = adjacent.registerValues[registerIndex];
                        }
                    }
                }
                ctx.Rip += adjacent.lastLoopOffset +
                    (instruction.kind == irx::Kind::ClzeroLoop ? instruction.length - 9 : instruction.length);
                ReportInstruction(instruction.kind, rip, stats, lines, lines > 1,
                                  adjacent.lastLoopOffset != 0);
                return EXCEPTION_CONTINUE_EXECUTION;
            }
        case irx::Kind::Rdpru:
            {
                LARGE_INTEGER counter{};
                QueryPerformanceCounter(&counter);
                const auto value = static_cast<DWORD>(ctx.Rcx) <= 1 ? static_cast<DWORD64>(counter.QuadPart) : 0;
                ctx.Rax = value & UINT32_MAX;
                ctx.Rdx = value >> 32;
                break;
            }
        case irx::Kind::Rdpid:
            *registers[instruction.destination] = GetCurrentProcessorNumber();
            break;
        case irx::Kind::Extrq:
            {
                auto length = instruction.fieldLength;
                auto index = instruction.fieldIndex;
                if (instruction.source >= 0)
                {
                    const auto fields = xmm[instruction.source].Low;
                    length = static_cast<unsigned>(fields & 0xff);
                    index = static_cast<unsigned>((fields >> 8) & 0xff);
                }
                auto& dst = xmm[instruction.destination];
                dst.Low = irx::Extract(dst.Low, length, index);
                dst.High = 0;
                break;
            }
        case irx::Kind::Insertq:
            {
                auto& dst = xmm[instruction.destination];
                const auto src = xmm[instruction.source];
                const auto fields = static_cast<ULONGLONG>(src.High);
                const auto length = instruction.registerField
                                        ? static_cast<unsigned>(fields & 0xff)
                                        : instruction.fieldLength;
                const auto index = instruction.registerField
                                       ? static_cast<unsigned>((fields >> 8) & 0xff)
                                       : instruction.fieldIndex;
                dst.Low = irx::Insert(dst.Low, src.Low, length, index);
                dst.High = 0;
                break;
            }
        default:
            return EXCEPTION_CONTINUE_SEARCH;
        }
        ctx.Rip += instruction.length;
        ReportInstruction(instruction.kind, rip, stats);
        return EXCEPTION_CONTINUE_EXECUTION;
    }

    // Diagnostic only: fixed stack buffer, no managed callback or heap allocation.
    // Do not modify the exception context or consume breakpoint exceptions.
    void ReportBreakpoint(const EXCEPTION_POINTERS& exception) noexcept
    {
        if (InterlockedIncrement(&breakpointReports) > 16)
        {
            return;
        }
        char message[256]{};
        char* cursor = message;
        const auto address = reinterpret_cast<ULONG_PTR>(exception.ExceptionRecord->ExceptionAddress);
        AppendText(cursor, "[veh] First-chance breakpoint address=");
        AppendHex(cursor, address);
        AppendText(cursor, " rip=");
        AppendHex(cursor, exception.ContextRecord->Rip);
        AppendText(cursor, " thread=");
        AppendHex(cursor, GetCurrentThreadId());
        for (unsigned i = 0; i < rangeCount; ++i)
        {
            if (address >= ranges[i].start && address < ranges[i].end)
            {
                AppendText(cursor, " image-base=");
                AppendHex(cursor, ranges[i].start);
                AppendText(cursor, " rva=");
                AppendHex(cursor, address - ranges[i].start);
                break;
            }
        }
        AppendText(cursor, " (not handled)\r\n");
        WriteDiagnostic(message, static_cast<DWORD>(cursor - message));
    }

    // First-chance only. No heap allocation, guest memory dereference, or
    // exception recovery. The operating system still decides whether to unwind.
    void ReportAccessViolation(const EXCEPTION_POINTERS& exception) noexcept
    {
        const auto& ctx = *exception.ContextRecord;
        const auto& record = *exception.ExceptionRecord;
        if (!imageIndex.Contains(static_cast<ULONG_PTR>(ctx.Rip)) ||
            InterlockedIncrement(&accessViolationReports) > 32)
        {
            return;
        }

        char message[1536]{};
        char* cursor = message;
        AppendText(cursor, "[veh] guest first-chance AV tid=");
        AppendHex(cursor, GetCurrentThreadId());
        AppendText(cursor, " rip=");
        AppendHex(cursor, ctx.Rip);
        for (unsigned i = 0; i < rangeCount; ++i)
        {
            if (ctx.Rip >= ranges[i].start && ctx.Rip < ranges[i].end)
            {
                AppendText(cursor, " image-base=");
                AppendHex(cursor, ranges[i].start);
                AppendText(cursor, " rva=");
                AppendHex(cursor, ctx.Rip - ranges[i].start);
                break;
            }
        }
        if (record.NumberParameters >= 2)
        {
            AppendText(cursor, " access=");
            AppendHex(cursor, record.ExceptionInformation[0]);
            const auto target = record.ExceptionInformation[1];
            AppendText(cursor, " target=");
            AppendHex(cursor, target);
            MEMORY_BASIC_INFORMATION mbi{};
            if (VirtualQuery(reinterpret_cast<const void*>(target), &mbi, sizeof(mbi)) == sizeof(mbi))
            {
                AppendText(cursor, " region=");
                AppendHex(cursor, reinterpret_cast<ULONG_PTR>(mbi.BaseAddress));
                AppendText(cursor, " size=");
                AppendHex(cursor, mbi.RegionSize);
                AppendText(cursor, " state=");
                AppendHex(cursor, mbi.State);
                AppendText(cursor, " protect=");
                AppendHex(cursor, mbi.Protect);
            }
        }
        const char* names[] = {
            " rax=", " rcx=", " rdx=", " rbx=", " rsp=", " rbp=", " rsi=", " rdi=",
            " r8=", " r9=", " r10=", " r11=", " r12=", " r13=", " r14=", " r15="
        };
        const DWORD64 values[] = {
            ctx.Rax, ctx.Rcx, ctx.Rdx, ctx.Rbx, ctx.Rsp, ctx.Rbp, ctx.Rsi, ctx.Rdi,
            ctx.R8, ctx.R9, ctx.R10, ctx.R11, ctx.R12, ctx.R13, ctx.R14, ctx.R15
        };
        for (unsigned i = 0; i < 16; ++i)
        {
            AppendText(cursor, names[i]);
            AppendHex(cursor, values[i]);
        }
        AppendText(cursor, " flags=");
        AppendHex(cursor, ctx.EFlags);
        AppendText(cursor, " (not handled)\r\n");
        WriteDiagnostic(message, static_cast<DWORD>(cursor - message));
    }

    LONG CALLBACK Handle(EXCEPTION_POINTERS* exception) noexcept
    {
        if (!exception || !exception->ExceptionRecord || !exception->ContextRecord)
        {
            return EXCEPTION_CONTINUE_SEARCH;
        }
        const auto code = exception->ExceptionRecord->ExceptionCode;
        if (code != EXCEPTION_ILLEGAL_INSTRUCTION && code != EXCEPTION_BREAKPOINT &&
            code != EXCEPTION_ACCESS_VIOLATION)
        {
            return EXCEPTION_CONTINUE_SEARCH;
        }
        if (!active.load(std::memory_order_acquire))
        {
            return EXCEPTION_CONTINUE_SEARCH;
        }
        const auto rip = static_cast<ULONG_PTR>(exception->ContextRecord->Rip);
        const auto faultAddress = reinterpret_cast<ULONG_PTR>(exception->ExceptionRecord->ExceptionAddress);
        if (!imageIndex.Contains(code == EXCEPTION_BREAKPOINT ? faultAddress : rip))
        {
            return EXCEPTION_CONTINUE_SEARCH;
        }
        const auto previousError = GetLastError();
        const auto entry = handlerGate.TryEnter(GetCurrentThreadId());
        if (!entry.slot)
        {
            // Never consume a guest exception merely because the guard is full
            // or the same thread is already emulating another instruction.
            // Do not perform potentially recursive I/O on a reentrant path.
            if (!entry.reentrant && InterlockedIncrement(&guardReports) <= 8)
            {
                constexpr char message[] = "[veh] IRX-R07-VEH guard capacity/contended; exception not handled.\r\n";
                WriteDiagnostic(message, sizeof(message) - 1);
            }
            SetLastError(previousError);
            return EXCEPTION_CONTINUE_SEARCH;
        }
        LONG result = EXCEPTION_CONTINUE_SEARCH;
        __try
        {
            if (code == EXCEPTION_BREAKPOINT)
            {
                ReportBreakpoint(*exception);
            }
            else if (code == EXCEPTION_ACCESS_VIOLATION)
            {
                ReportAccessViolation(*exception);
            }
            else
            {
                result = Emulate(*exception->ContextRecord);
                if (result == EXCEPTION_CONTINUE_SEARCH && InterlockedIncrement(&refusedReports) <= 16)
                {
                    char message[192]{};
                    char* cursor = message;
                    AppendText(cursor, "[veh] IRX-R07-VEH refused illegal instruction rip=");
                    AppendHex(cursor, rip);
                    AppendText(cursor, " tid=");
                    AppendHex(cursor, GetCurrentThreadId());
                    AppendText(cursor, " (not handled)\r\n");
                    WriteDiagnostic(message, static_cast<DWORD>(cursor - message));
                }
            }
        }
        __except (EXCEPTION_EXECUTE_HANDLER)
        {
            // A mapping can change between VirtualQuery and the actual access.
            result = EXCEPTION_CONTINUE_SEARCH;
        }
        handlerGate.Leave(entry);
        SetLastError(previousError);
        return result;
    }
}

static DWORD InstallHandlerCore(const ImageRange* input, unsigned count, const ImageRange* prepared,
                                unsigned preparedCount, const irx::InstructionHandlerOptions* options) noexcept
{
    // Called once, before title threads start. Ranges immutable until process exit.
    if (!input || count == 0 || count > MaxRanges || registration || !options ||
        options->size != sizeof(irx::InstructionHandlerOptions) || options->flags & ~irx::InstructionHandlerFlags)
    {
        return ERROR_INVALID_PARAMETER;
    }
    for (unsigned i = 0; i < count; ++i)
    {
        if (input[i].start >= input[i].end)
        {
            return ERROR_INVALID_PARAMETER;
        }
        ranges[i] = input[i];
    }
    if (!(prepared ? imageIndex.BuildPrepared(prepared, preparedCount) : imageIndex.Build(ranges, count)))
    {
        return ERROR_INVALID_PARAMETER;
    }

    SYSTEM_INFO systemInformation{};
    GetSystemInfo(&systemInformation);
    systemPageSize = systemInformation.dwPageSize;
    rangeCount = count;
    batchClzero = (options->flags & irx::BatchClzero) != 0;
    profileInstructions = (options->flags & irx::ProfileInstructions) != 0;
    useResidentPageQueries = (options->flags & irx::ResidentPageQueries) != 0;
    registration = AddVectoredExceptionHandler(1, Handle);
    if (!registration)
    {
        const auto error = GetLastError();
        return error ? error : ERROR_GEN_FAILURE;
    }
    active.store(true, std::memory_order_release);
    constexpr char version[] =
        "[performance] IRX-R09-VEH active: process-owned guard; guest-only dispatch; no static TLS.\r\n";
    WriteDiagnostic(version, sizeof(version) - 1);
    const char* message = batchClzero
                              ? "[performance] IRX-R28-VEH: CLZERO batching enabled (experimental).\r\n"
                              : "[performance] IRX-R28-VEH: CLZERO batching disabled.\r\n";
    WriteDiagnostic(message, static_cast<DWORD>(std::strlen(message)));
    const char* queryMessage = useResidentPageQueries
                                   ? "[performance] Resident-page CLZERO validation enabled; fresh exact-RW page query with region fallback.\r\n"
                                   : "[performance] Resident-page CLZERO validation disabled; region validation active.\r\n";
    WriteDiagnostic(queryMessage, static_cast<DWORD>(std::strlen(queryMessage)));
    const char* fetchMessage = useResidentPageQueries
                                   ? "[performance] IRX-R09-FETCH: fresh resident executable-page window; region fallback; resident counters include fetches.\r\n"
                                   : "[performance] IRX-R09-FETCH: region validation active.\r\n";
    WriteDiagnostic(fetchMessage, static_cast<DWORD>(std::strlen(fetchMessage)));
    return ERROR_SUCCESS;
}

extern "C" __declspec(dllexport) DWORD WINAPI IrxInstallPreparedHandlerWithOptions(
    const ImageRange* input, const unsigned count, const ImageRange* prepared, const unsigned preparedCount,
    const irx::InstructionHandlerOptions* options) noexcept
{
    if (!input || !prepared || preparedCount == 0 || preparedCount > count || count > MaxRanges)
    {
        return ERROR_INVALID_PARAMETER;
    }
    // Require exactly the original union, even for a caller outside the managed loader.
    for (unsigned i = 0; i < count; ++i)
    {
        auto covered = false;
        for (unsigned j = 0; j < preparedCount; ++j)
        {
            if (input[i].start < input[i].end && prepared[j].start <= input[i].start &&
                prepared[j].end >= input[i].end)
            {
                covered = true;
                break;
            }
        }
        if (!covered)
        {
            return ERROR_INVALID_PARAMETER;
        }
    }
    for (unsigned j = 0; j < preparedCount; ++j)
    {
        auto cursor = prepared[j].start;
        if (cursor >= prepared[j].end)
        {
            return ERROR_INVALID_PARAMETER;
        }
        while (cursor < prepared[j].end)
        {
            auto next = cursor;
            for (unsigned i = 0; i < count; ++i)
            {
                if (input[i].start <= cursor && input[i].end > next)
                {
                    next = input[i].end;
                }
            }
            if (next == cursor || next > prepared[j].end)
            {
                return ERROR_INVALID_PARAMETER;
            }
            cursor = next;
        }
    }
    return InstallHandlerCore(input, count, prepared, preparedCount, options);
}

extern "C" __declspec(dllexport) DWORD WINAPI IrxInstallHandlerWithOptions(
    const ImageRange* input, const unsigned count,
    const irx::InstructionHandlerOptions*
    options) noexcept
{
    return InstallHandlerCore(input, count, nullptr, 0, options);
}

extern "C" __declspec(dllexport) DWORD WINAPI IrxInstallHandler(const ImageRange* input, const unsigned count) noexcept
{
    const irx::InstructionHandlerOptions options{
        .size = sizeof(irx::InstructionHandlerOptions),
        .flags = (Enabled(L"IRX_VEH_BATCH_CLZERO") ? irx::BatchClzero : 0U) |
        (Enabled(L"IRX_VEH_PROFILE") ? irx::ProfileInstructions : 0U)
    };

    return IrxInstallHandlerWithOptions(input, count, &options);
}

extern "C" __declspec(dllexport) DWORD WINAPI IrxProbeClearCacheLine(ULONG_PTR address, DWORD residentPageQuery,
                                                                     irx::WritableCacheLineProbeResult* result) noexcept
{
    if (!result || result->size != sizeof(irx::WritableCacheLineProbeResult) || residentPageQuery > 1)
    {
        return ERROR_INVALID_PARAMETER;
    }

    *result = {};
    result->size = static_cast<std::uint32_t>(sizeof(irx::WritableCacheLineProbeResult));
    SYSTEM_INFO systemInformation{};
    GetSystemInfo(&systemInformation);
    irx::MemoryAccessStatistics statistics{};

    __try
    {
        const auto validatedEnd = irx::QueryWritableCacheLine(address, systemInformation.dwPageSize,
                                                              residentPageQuery != 0, nullptr, &statistics);
        result->validatedEnd = validatedEnd;

        if (address <= UINTPTR_MAX - irx::CacheLineBytes && validatedEnd >= address + irx::CacheLineBytes)
        {
            std::memset(reinterpret_cast<void*>(address), 0, irx::CacheLineBytes);
            result->cleared = 1;
        }
    }
    __except (EXCEPTION_EXECUTE_HANDLER)
    {
        result->accessFaulted = 1;
    }

    result->residentPageQueries = static_cast<DWORD>(statistics.residentPageQueries);
    result->residentPageHits = static_cast<DWORD>(statistics.residentPageHits);
    result->regionQueries = static_cast<DWORD>(statistics.destinationRegionQueries);

    return ERROR_SUCCESS;
}

extern "C" __declspec(dllexport) void WINAPI IrxDisableHandler() noexcept
{
    // Keep DLL and registration resident. A handler may already be in flight.
    active.store(false, std::memory_order_release);
}

extern "C" __declspec(dllexport) BOOL WINAPI IrxTryPublishResidentScalar(
    ULONG_PTR address, ULONG64 value, const unsigned bytes) noexcept
{
    return irx::TryPublishResidentScalar(address, value, bytes) ? TRUE : FALSE;
}

extern "C" __declspec(dllexport) BOOL WINAPI IrxTryStoreValidatedScalar(
    ULONG_PTR address, ULONG64 value, const unsigned bytes) noexcept
{
    return irx::TryStoreValidatedScalar(address, value, bytes) ? TRUE : FALSE;
}

extern "C" __declspec(dllexport) int WINAPI IrxTryPublishBufferPattern(
    ULONG_PTR address, SIZE_T capacity, const std::uint32_t* pattern, SIZE_T patternWords,
    SIZE_T count, SIZE_T strideWords) noexcept
{
    return static_cast<int>(irx::TryPublishBufferPattern(address, capacity, pattern,
                                                         patternWords, count, strideWords));
}

extern "C" __declspec(dllexport) int WINAPI IrxTryPublishMaskedBuffer(
    ULONG_PTR address, SIZE_T capacity, const std::uint32_t* source, SIZE_T words,
    const std::uint64_t* masks, SIZE_T maskCount) noexcept
{
    return static_cast<int>(irx::TryPublishMaskedBuffer(address, capacity, source, words, masks, maskCount));
}
