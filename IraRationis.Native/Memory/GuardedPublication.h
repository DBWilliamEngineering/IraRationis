// /*
// * @file GuardedPublication.h
// * @path D:\Projects\Emulator\IraRationis\IraRationis.Native\Memory\GuardedPublication.h
// * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
// * @author Damon William
// * @date 12-06-2026::16:12:40
// */

#pragma once

#include <Windows.h>
#include <Psapi.h>
#include <cstdint>
#include "CacheLineAccess.h"

namespace irx
{
    // The two scalar widths supported by the interlocked publication ABI.
    inline constexpr unsigned GuardedScalar32Bytes = sizeof(std::uint32_t);
    inline constexpr unsigned GuardedScalar64Bytes = sizeof(std::uint64_t);

    // Keep the fault-sensitive interlocked write in the native boundary. Both managed and
    // native admission paths call this routine only after a fresh resident-page query.
    inline bool TryStoreValidatedScalar(std::uintptr_t address, std::uint64_t value, unsigned bytes) noexcept
    {
        if ((bytes != GuardedScalar32Bytes && bytes != GuardedScalar64Bytes) || address == 0 || address % bytes != 0 ||
            address > UINTPTR_MAX - bytes)
        {
            return false;
        }
        __try
        {
            if (bytes == GuardedScalar32Bytes)
            {
                InterlockedExchange(reinterpret_cast<volatile LONG*>(address), static_cast<LONG>(value));
            }
            else
            {
                InterlockedExchange64(reinterpret_cast<volatile LONG64*>(address), static_cast<LONG64>(value));
            }
            return true;
        }
        __except (EXCEPTION_EXECUTE_HANDLER)
        {
            // The mapping may have changed after the query. Never report success.
            return false;
        }
    }

    inline bool TryPublishResidentScalar(std::uintptr_t address, std::uint64_t value, unsigned bytes) noexcept
    {
        if ((bytes != GuardedScalar32Bytes && bytes != GuardedScalar64Bytes) || address == 0 || address % bytes != 0 ||
            address > UINTPTR_MAX - bytes)
        {
            return false;
        }
        PSAPI_WORKING_SET_EX_INFORMATION page{};
        page.VirtualAddress = reinterpret_cast<void*>(address);
        if (!K32QueryWorkingSetEx(GetCurrentProcess(), &page, static_cast<DWORD>(sizeof(page))))
        {
            return false;
        }
        const auto attributes = page.VirtualAttributes;
        if (!CanUseResidentPage(true, attributes.Valid != 0, attributes.Bad != 0,
                                static_cast<std::uint32_t>(attributes.Win32Protection)))
        {
            return false;
        }
        return TryStoreValidatedScalar(address, value, bytes);
    }
}
