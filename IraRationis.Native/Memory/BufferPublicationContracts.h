// Portable IRX geometry and sparse-write contracts, also run by the native build.
#pragma once

#include "BufferPublicationGeometry.h"
#include <array>

namespace irx
{
    inline bool VerifyBufferPublicationGeometry() noexcept
    {
        constexpr std::uint32_t sentinel = 0xD15EA5E;
        constexpr std::size_t count = 11;
        constexpr std::size_t stride = 5;
        constexpr std::array<std::uint32_t, 2> pattern{ 7, 13 };
        std::array<std::uint32_t, count * stride> target{};
        target.fill(sentinel);
        std::size_t extent = 0;
        const auto address = reinterpret_cast<std::uintptr_t>(target.data());
        const auto capacity = target.size() * PublicationWordBytes;
        if (!TryPatternExtent(address, capacity, count, stride, pattern.size(), extent)
            || extent != ((count - 1) * stride + pattern.size()) * PublicationWordBytes
            || TryPatternExtent(address, capacity, count, 1, pattern.size(), extent)
            || TryPatternExtent(address, capacity, 0, stride, pattern.size(), extent)
            || TryPatternExtent(address, capacity, count, UINTPTR_MAX, pattern.size(), extent)
            || TryPatternExtent(UINTPTR_MAX - 3, capacity, 1, 2, 2, extent)
            || TryPatternExtent(address, capacity - 4 * PublicationWordBytes, count, stride, pattern.size(), extent))
        {
            return false;
        }

        StoreValidatedPattern(target.data(), pattern.data(), count, stride, pattern.size());
        for (std::size_t i = 0; i < target.size(); ++i)
        {
            const auto column = i % stride;
            if (target[i] != (column < pattern.size() ? pattern[column] : sentinel))
            {
                return false;
            }
        }

        constexpr std::size_t words = PublicationMaskBits + 3;
        std::array<std::uint32_t, words> masked{};
        std::array<std::uint32_t, words> source{};
        masked.fill(sentinel);
        source.fill(19);
        std::array<std::uint64_t, 2> masks{ 1ULL << (PublicationMaskBits - 1), 5 };
        const auto maskedAddress = reinterpret_cast<std::uintptr_t>(masked.data());
        const auto maskedBytes = masked.size() * PublicationWordBytes;
        if (!TryMaskedExtent(maskedAddress, maskedBytes, words, masks.size(), extent)
            || extent != maskedBytes || !MaskPaddingIsClear(words, masks.data(), masks.size())
            || TryMaskedExtent(maskedAddress, maskedBytes, words, 1, extent))
        {
            return false;
        }

        StoreValidatedMask(masked.data(), source.data(), masks.data(), masks.size());
        for (std::size_t i = 0; i < words; ++i)
        {
            const auto selected = (masks[i / PublicationMaskBits] >> (i % PublicationMaskBits)) & 1;
            if (masked[i] != (selected != 0 ? source[i] : sentinel))
            {
                return false;
            }
        }

        masks[1] |= 1ULL << 3;
        return !MaskPaddingIsClear(words, masks.data(), masks.size());
    }
}
