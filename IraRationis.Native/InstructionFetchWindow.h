// SPDX-License-Identifier: GPL-3.0-or-later
#pragma once
#include <cstdint>
#include <limits>

namespace irx
{
    // Retain the existing decoder's bounded lookahead. This is not the maximum
    // architectural x86 instruction size; the decoder also recognizes loops.
    inline constexpr std::uintptr_t InstructionFetchBytes = 16;
    inline constexpr std::uint32_t ExecuteRead = 0x20;
    inline constexpr std::uint32_t ExecuteReadWrite = 0x40;

    constexpr bool FitsInstructionFetchWindow(std::uintptr_t address, std::uintptr_t pageSize) noexcept
    {
        if (pageSize < InstructionFetchBytes || (pageSize & (pageSize - 1)) != 0
            || address > (std::numeric_limits<std::uintptr_t>::max)() - InstructionFetchBytes)
        {
            return false;
        }
        return pageSize - address % pageSize >= InstructionFetchBytes;
    }

    constexpr bool CanUseResidentInstructionPage(bool badPage, std::uint32_t protection) noexcept
    {
        // Exact protections only. Guard, no-access, execute-only and modifiers
        // fall back to the full region query; no permission state is retained.
        return !badPage && (protection == ExecuteRead || protection == ExecuteReadWrite);
    }
}
