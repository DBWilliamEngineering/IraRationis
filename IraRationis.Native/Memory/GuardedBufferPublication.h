// IRX: fault-contained publication into lifetime-protected CPU-authoritative backing.
#pragma once

#include <Windows.h>
#include "BufferPublicationGeometry.h"

namespace irx
{
    // Preflight the whole proved extent before the first store. Only ordinary writable
    // private or mapped memory is admitted. Unusual page types retain the old path.
    inline bool PreflightBufferPublication(std::uintptr_t address, std::size_t bytes) noexcept
    {
        if (address == 0 || bytes == 0 || bytes > UINTPTR_MAX - address)
        {
            return false;
        }

        const auto end = address + bytes;
        auto cursor = address;
        while (cursor < end)
        {
            MEMORY_BASIC_INFORMATION information{};
            if (!VirtualQuery(reinterpret_cast<const void*>(cursor), &information, sizeof(information))
                || information.State != MEM_COMMIT || information.Protect != PAGE_READWRITE
                || (information.Type != MEM_PRIVATE && information.Type != MEM_MAPPED))
            {
                return false;
            }

            const auto base = reinterpret_cast<std::uintptr_t>(information.BaseAddress);
            if (base > cursor || information.RegionSize > UINTPTR_MAX - base
                || base + information.RegionSize <= cursor)
            {
                return false;
            }

            cursor = base + information.RegionSize;
        }

        return true;
    }

    inline int BufferPublicationExceptionFilter(DWORD code) noexcept
    {
        return code == EXCEPTION_ACCESS_VIOLATION || code == EXCEPTION_IN_PAGE_ERROR
               || code == EXCEPTION_GUARD_PAGE
                   ? EXCEPTION_EXECUTE_HANDLER
                   : EXCEPTION_CONTINUE_SEARCH;
    }

    inline BufferPublicationResult TryPublishBufferPattern(std::uintptr_t address, std::size_t capacity,
                                                           const std::uint32_t* pattern, std::size_t patternWords,
                                                           std::size_t count,
                                                           std::size_t strideWords) noexcept
    {
        std::size_t bytes = 0;
        if (!pattern || !TryPatternExtent(address, capacity, count, strideWords, patternWords, bytes)
            || !PreflightBufferPublication(address, bytes))
        {
            return BufferPublicationResult::Refused;
        }

        // No C++ objects requiring unwinding may be created in this SEH function.
        __try
        {
            std::uint32_t local[PublicationMaximumPatternWords]{};
            std::memcpy(local, pattern, patternWords * PublicationWordBytes);
            StoreValidatedPattern(reinterpret_cast<std::uint32_t*>(address), local,
                                  count, strideWords, patternWords);
            MemoryBarrier();
            return BufferPublicationResult::Completed;
        }
        __except (BufferPublicationExceptionFilter(GetExceptionCode()))
        {
            // A store may already have happened. Never replay this operation as a fallback.
            return BufferPublicationResult::Faulted;
        }
    }

    inline BufferPublicationResult TryPublishMaskedBuffer(std::uintptr_t address, std::size_t capacity,
                                                          const std::uint32_t* source, std::size_t words,
                                                          const std::uint64_t* masks,
                                                          std::size_t maskCount) noexcept
    {
        std::size_t bytes = 0;
        if (!source || !masks || !TryMaskedExtent(address, capacity, words, maskCount, bytes)
            || !PreflightBufferPublication(address, bytes))
        {
            return BufferPublicationResult::Refused;
        }

        __try
        {
            if (!MaskPaddingIsClear(words, masks, maskCount))
            {
                return BufferPublicationResult::Refused;
            }

            StoreValidatedMask(reinterpret_cast<std::uint32_t*>(address), source, masks, maskCount);
            MemoryBarrier();
            return BufferPublicationResult::Completed;
        }
        __except (BufferPublicationExceptionFilter(GetExceptionCode()))
        {
            return BufferPublicationResult::Faulted;
        }
    }
}
