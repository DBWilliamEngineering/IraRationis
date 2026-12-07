// IRX native regression: real writable, protected and mapped backing.
#pragma once

#include "GuardedBufferPublication.h"
#include "BufferPublicationContracts.h"
#include <iterator>

namespace irx
{
    inline bool VerifyGuardedBufferPublication() noexcept
    {
        if (!VerifyBufferPublicationGeometry())
        {
            return false;
        }

        SYSTEM_INFO info{};
        GetSystemInfo(&info);
        const auto pageBytes = static_cast<std::size_t>(info.dwPageSize);
        const auto allocationBytes = pageBytes * 2;
        auto* memory = static_cast<std::uint32_t*>(VirtualAlloc(nullptr, allocationBytes,
                                                                MEM_RESERVE | MEM_COMMIT, PAGE_READWRITE));
        if (!memory)
        {
            return false;
        }

        constexpr std::uint32_t sentinel = 0xCAFE1234;
        constexpr std::uint32_t pattern[]{17, 31};
        constexpr std::size_t stride = 4;
        constexpr std::size_t count = 8;
        const auto address = reinterpret_cast<std::uintptr_t>(memory);
        std::fill_n(memory, allocationBytes / PublicationWordBytes, sentinel);
        const auto patternResult = TryPublishBufferPattern(address, allocationBytes,
                                                           pattern, std::size(pattern), count, stride);
        auto valid = patternResult == BufferPublicationResult::Completed;
        for (std::size_t i = 0; i < count * stride; ++i)
        {
            const auto column = i % stride;
            valid = valid && memory[i] == (column < std::size(pattern) ? pattern[column] : sentinel);
        }

        constexpr std::uint32_t source[]{2, 3, 5, 7};
        constexpr std::uint64_t selection = 0b1010;
        constexpr std::uint64_t invalidSelection = 0b10000;
        valid = valid && TryPublishMaskedBuffer(address, allocationBytes,
                                                source, std::size(source), &selection,
                                                1) == BufferPublicationResult::Completed
            && memory[0] == pattern[0] && memory[1] == source[1]
            && memory[2] == sentinel && memory[3] == source[3];
        valid = valid && TryPublishMaskedBuffer(address, allocationBytes,
                                                source, std::size(source), &invalidSelection,
                                                1) == BufferPublicationResult::Refused;

        auto* lastWord = memory + pageBytes / PublicationWordBytes - 1;
        DWORD previous = 0;
        const auto protectedPage = VirtualProtect(memory + pageBytes / PublicationWordBytes,
                                                  pageBytes, PAGE_READONLY, &previous) != FALSE;
        const auto crossPage = TryPublishBufferPattern(reinterpret_cast<std::uintptr_t>(lastWord),
                                                       pageBytes + PublicationWordBytes, pattern, std::size(pattern), 1,
                                                       std::size(pattern));
        valid = valid && protectedPage && crossPage == BufferPublicationResult::Refused
            && *lastWord == sentinel;
        VirtualFree(memory, 0, MEM_RELEASE);

        const auto section = CreateFileMappingW(INVALID_HANDLE_VALUE, nullptr, PAGE_READWRITE,
                                                0, info.dwPageSize, nullptr);
        if (!section)
        {
            return false;
        }

        auto* mapped = static_cast<std::uint32_t*>(MapViewOfFile(section, FILE_MAP_WRITE, 0, 0, pageBytes));
        if (!mapped)
        {
            CloseHandle(section);
            return false;
        }

        valid = valid && TryPublishBufferPattern(reinterpret_cast<std::uintptr_t>(mapped), pageBytes,
                                                 pattern, std::size(pattern), count,
                                                 stride) == BufferPublicationResult::Completed
            && mapped[0] == pattern[0] && mapped[stride + 1] == pattern[1] && mapped[2] == 0;
        UnmapViewOfFile(mapped);
        CloseHandle(section);
        return valid;
    }
}
