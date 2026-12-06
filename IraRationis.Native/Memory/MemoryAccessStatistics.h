// /*
// * @file MemoryAccessStatistics.h
// * @path D:\Projects\Emulator\IraRationis\IraRationis.Native\Memory\MemoryAccessStatistics.h
// * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
// * @author Damon William
// * @date 12-06-2026::16:12:40
// */

#pragma once

#include <cstdint>

namespace irx
{
    struct MemoryAccessStatistics
    {
        std::uint64_t instructionRegionQueries = 0;
        std::uint64_t destinationRegionQueries = 0;
        std::uint64_t residentPageQueries = 0;
        std::uint64_t residentPageHits = 0;
    };
}
