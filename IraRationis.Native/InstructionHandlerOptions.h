// /*
// * @file InstructionHandlerOptions.h
// * @path D:\Projects\Emulator\IraRationis\IraRationis.Native\InstructionHandlerOptions.h
// * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
// * @author Damon William
// * @date 12-06-2026::16:12:40
// */

#pragma once

#include <cstdint>

namespace irx
{
    struct InstructionHandlerOptions
    {
        std::uint32_t size;
        std::uint32_t flags;
    };

    static_assert(sizeof(InstructionHandlerOptions) == 8);

    constexpr std::uint32_t BatchClzero = 1;
    constexpr std::uint32_t ProfileInstructions = 2;
    constexpr std::uint32_t ResidentPageQueries = 4;
    constexpr std::uint32_t InstructionHandlerFlags = BatchClzero | ProfileInstructions | ResidentPageQueries;
}
