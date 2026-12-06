// /*
// * @file AdjacentClzeroBatch.h
// * @path D:\Projects\Emulator\IraRationis\IraRationis.Native\AdjacentClzeroBatch.h
// * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
// * @author Damon William
// * @date 12-06-2026::16:12:40
// */

#pragma once

#include <cstddef>
#include <cstdint>
#include "InstructionDecoder.h"

namespace irx
{
    struct AdjacentClzeroBatch
    {
        static constexpr unsigned lineBytes = 64;
        static constexpr unsigned registerCount = 16;
        static constexpr unsigned loopBytes = 12;
        static constexpr unsigned maximumLinks = 4;
        static constexpr unsigned moveBytes = 3;
        static constexpr unsigned addBytes = 7;

        std::uint64_t registerValues[registerCount]{};
        std::uint32_t changedRegisters = 0;
        unsigned lastLoopOffset = 0;
        std::uint64_t endAddress = 0;

        void Extend(const std::uint8_t* code, std::size_t codeBytes, std::uint64_t writableEnd,
                    std::uint64_t maximumEnd) noexcept
        {
            constexpr std::uint8_t linkPadding[] = {0x66, 0x2e, 0x0f, 0x1f, 0x84, 0, 0, 0, 0, 0};
            constexpr auto linkBytes = moveBytes + addBytes + sizeof(linkPadding);

            // O(maximumLinks). All intervening operations are register arithmetic and padding.
            for (unsigned linkIndex = 0; linkIndex < maximumLinks; ++linkIndex)
            {
                const auto linkOffset = lastLoopOffset + loopBytes;
                const auto nextLoop = linkOffset + linkBytes;
                if (codeBytes < nextLoop + loopBytes)
                {
                    return;
                }

                const auto* link = code + linkOffset;
                const auto registerIndex = ((link[0] & 4U) << 1) | ((link[2] >> 3) & 7U);
                if ((link[0] & ~4U) != 0x48 || link[1] != 0x89 || (link[2] & 0xc7) != 0xc0 ||
                    registerIndex == 0 || registerIndex == 4 || registerValues[registerIndex] != endAddress ||
                    link[3] != (0x48 | (registerIndex >> 3)) || link[4] != 0x81 ||
                    link[5] != (0xc0 | (registerIndex & 7U)))
                {
                    return;
                }

                std::uint32_t additionalBytes = 0;
                for (unsigned byteIndex = 0; byteIndex < sizeof(additionalBytes); ++byteIndex)
                {
                    additionalBytes |= static_cast<std::uint32_t>(link[moveBytes + 3 + byteIndex]) << (8 * byteIndex);
                }

                if (additionalBytes == 0 || additionalBytes % lineBytes != 0 || endAddress > maximumEnd ||
                    endAddress > writableEnd || additionalBytes > maximumEnd - endAddress ||
                    additionalBytes > writableEnd - endAddress)
                {
                    return;
                }

                for (unsigned byteIndex = 0; byteIndex < sizeof(linkPadding); ++byteIndex)
                {
                    if (link[moveBytes + addBytes + byteIndex] != linkPadding[byteIndex])
                    {
                        return;
                    }
                }

                const auto next = Decode(code + nextLoop, loopBytes);
                if (next.kind != Kind::ClzeroLoop || next.length != loopBytes || next.address32 ||
                    next.destination != registerIndex)
                {
                    return;
                }

                endAddress += additionalBytes;
                registerValues[registerIndex] = endAddress;
                changedRegisters |= 1U << registerIndex;
                lastLoopOffset = static_cast<unsigned>(nextLoop);
            }
        }
    };
}
