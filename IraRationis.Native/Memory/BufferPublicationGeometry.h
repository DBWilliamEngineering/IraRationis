// Independently authored IRX buffer publication geometry and CPU kernels.
#pragma once

#include <algorithm>
#include <bit>
#include <cstddef>
#include <cstdint>
#include <cstring>
#include <limits>

namespace irx
{
    inline constexpr std::size_t PublicationWordBytes = sizeof(std::uint32_t);
    inline constexpr std::size_t PublicationMaskBits = std::numeric_limits<std::uint64_t>::digits;
    inline constexpr std::size_t PublicationMaximumPatternWords = 4;
    inline constexpr std::size_t PublicationMaximumBytes = 16 * 1024 * 1024;

    enum class BufferPublicationResult : int
    {
        Faulted = -1,
        Refused = 0,
        Completed = 1
    };

    // The exclusive end must fit; count is a record count, not a span length.
    inline constexpr bool TryPatternExtent(std::uintptr_t address, std::size_t capacity,
                                          std::size_t count, std::size_t strideWords,
                                          std::size_t patternWords, std::size_t& bytes) noexcept
    {
        bytes = 0;
        if (address == 0 || address % PublicationWordBytes != 0 || count == 0
            || patternWords == 0 || patternWords > PublicationMaximumPatternWords
            || strideWords < patternWords || capacity > PublicationMaximumBytes)
        {
            return false;
        }

        const auto capacityWords = capacity / PublicationWordBytes;
        if (patternWords > capacityWords || count - 1 > (capacityWords - patternWords) / strideWords)
        {
            return false;
        }

        const auto extent = ((count - 1) * strideWords + patternWords) * PublicationWordBytes;
        if (extent > UINTPTR_MAX - address)
        {
            return false;
        }

        bytes = extent;
        return true;
    }

    inline constexpr std::size_t PublicationMaskCount(std::size_t words) noexcept
    {
        return words / PublicationMaskBits + (words % PublicationMaskBits != 0 ? 1 : 0);
    }

    inline constexpr bool TryMaskedExtent(std::uintptr_t address, std::size_t capacity,
                                         std::size_t words, std::size_t masks,
                                         std::size_t& bytes) noexcept
    {
        bytes = 0;
        if (address == 0 || address % PublicationWordBytes != 0 || words == 0
            || capacity > PublicationMaximumBytes || words > capacity / PublicationWordBytes
            || masks != PublicationMaskCount(words))
        {
            return false;
        }

        const auto extent = words * PublicationWordBytes;
        if (extent > UINTPTR_MAX - address)
        {
            return false;
        }

        bytes = extent;
        return true;
    }

    inline bool MaskPaddingIsClear(std::size_t words, const std::uint64_t* masks,
                                   std::size_t maskCount) noexcept
    {
        const auto tail = words % PublicationMaskBits;
        return tail == 0 || (masks[maskCount - 1] >> tail) == 0;
    }

    // Preconditions: bounds and permissions validated, pattern in stable local memory,
    // destination ownership held for the complete operation. Never touch sparse gaps.
    inline void StoreValidatedPattern(std::uint32_t* target, const std::uint32_t* pattern,
                                      std::size_t count, std::size_t strideWords,
                                      std::size_t patternWords) noexcept
    {
        if (strideWords == 1 && patternWords == 1)
        {
            std::fill_n(target, count, pattern[0]);
            return;
        }

        for (std::size_t record = 0; record < count; ++record)
        {
            std::memcpy(target + record * strideWords, pattern, patternWords * PublicationWordBytes);
        }
    }

    // Iterate only set bits. The source snapshot and bitmap remain pinned by the caller.
    inline void StoreValidatedMask(std::uint32_t* target, const std::uint32_t* source,
                                   const std::uint64_t* masks, std::size_t maskCount) noexcept
    {
        for (std::size_t block = 0; block < maskCount; ++block)
        {
            auto mask = masks[block];
            while (mask != 0)
            {
                const auto bit = static_cast<std::size_t>(std::countr_zero(mask));
                const auto index = block * PublicationMaskBits + bit;
                target[index] = source[index];
                mask &= mask - 1;
            }
        }
    }
}
