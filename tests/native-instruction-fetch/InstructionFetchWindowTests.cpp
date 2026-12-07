// SPDX-License-Identifier: GPL-3.0-or-later
#include "../../IraRationis.Native/InstructionFetchWindow.h"
#include <cassert>
#include <cstdint>
#include <limits>

int main()
{
    constexpr std::uintptr_t page = 4096;
    constexpr std::uintptr_t base = 0x10000;
    for (std::uintptr_t offset = 0; offset < page; ++offset)
    {
        assert(irx::FitsInstructionFetchWindow(base + offset, page)
            == (offset + irx::InstructionFetchBytes <= page));
    }
    assert(!irx::FitsInstructionFetchWindow(base, 0));
    assert(!irx::FitsInstructionFetchWindow(base, 4095));
    assert(!irx::FitsInstructionFetchWindow(base, 8));
    assert(!irx::FitsInstructionFetchWindow((std::numeric_limits<std::uintptr_t>::max)() - 7, page));
    for (std::uint32_t protection = 0; protection < 2048; ++protection)
    {
        const auto expected = protection == irx::ExecuteRead || protection == irx::ExecuteReadWrite;
        assert(irx::CanUseResidentInstructionPage(false, protection) == expected);
        assert(!irx::CanUseResidentInstructionPage(true, protection));
    }
}
