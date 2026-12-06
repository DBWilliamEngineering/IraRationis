// /*
// * @file WritableCacheLineProbeResult.h
// * @path D:\Projects\Emulator\IraRationis\IraRationis.Native\Memory\WritableCacheLineProbeResult.h
// * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
// * @author Damon William
// * @date 12-06-2026::16:12:40
// */

#pragma once

#include <cstdint>

namespace irx
{
    struct WritableCacheLineProbeResult
    {
        std::uint32_t size;
        std::uint32_t cleared;
        std::uint32_t residentPageQueries;
        std::uint32_t residentPageHits;
        std::uint32_t regionQueries;
        std::uint32_t accessFaulted;
        std::uint64_t validatedEnd;
    };

    static_assert(sizeof(WritableCacheLineProbeResult) == 32);
}
