// /*
// * @file CacheLineAccess.h
// * @path D:\Projects\Emulator\IraRationis\IraRationis.Native\Memory\CacheLineAccess.h
// * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
// * @author Damon William
// * @date 12-06-2026::16:12:40
// */

#pragma once

#include <cstdint>
#include <limits>

namespace irx
{
    constexpr std::uintptr_t CacheLineBytes = 64;

    constexpr bool IsCompleteCacheLineInPage(std::uintptr_t address, std::uintptr_t pageSize) noexcept
    {
        if (pageSize < CacheLineBytes || (pageSize & pageSize - 1) != 0 ||
            address % CacheLineBytes != 0 ||
            address > (std::numeric_limits<std::uintptr_t>::max)() - CacheLineBytes)
        {
            return false;
        }

        return pageSize - address % pageSize >= CacheLineBytes;
    }

    constexpr bool CanUseResidentPage(const bool querySucceeded, const bool attributesValid, const bool badPage,
                                      std::uint32_t protection) noexcept
    {
        constexpr std::uint32_t ordinaryReadWrite = 0x04;

        return querySucceeded && attributesValid && !badPage && protection == ordinaryReadWrite;
    }
}
