// Exception callback entry must not depend on compiler-managed TLS.
// Fixed process-owned storage. No allocation, blocking, or stale thread IDs.
#pragma once
#include <atomic>
#include <cstddef>
#include <cstdint>

namespace irx
{
    template <std::size_t Buckets = 256, std::size_t Ways = 16>
    class HandlerThreadGate final
    {
        static_assert(Buckets != 0 && (Buckets & (Buckets - 1)) == 0);
        static_assert(Ways != 0);
        static_assert(std::atomic<std::uint32_t>::is_always_lock_free);
        using Slot = std::atomic<std::uint32_t>;
        alignas(64) Slot slots_[Buckets][Ways]{};

    public:
        struct Entry
        {
            Slot* slot = nullptr;
            bool reentrant = false;
        };

        static constexpr std::size_t Bucket(std::uint32_t id) noexcept
        {
            // Mix aligned Windows thread IDs before masking the bucket.
            id ^= id >> 16;
            id *= UINT32_C(0x7feb352d);
            id ^= id >> 15;
            id *= UINT32_C(0x846ca68b);
            id ^= id >> 16;
            return id & (Buckets - 1);
        }

        Entry TryEnter(std::uint32_t id) noexcept
        {
            if (id == 0)
            {
                return {};
            }
            auto& bucket = slots_[Bucket(id)];
            // Scan the entire bucket BEFORE claiming a vacancy. An outer entry
            // can occupy a later slot even if an earlier owner has since left.
            // Only the owning OS thread can attempt another entry with this ID.
            for (std::size_t attempt = 0; attempt < Ways; ++attempt)
            {
                Slot* vacant = nullptr;
                for (auto& slot : bucket)
                {
                    const auto owner = slot.load(std::memory_order_acquire);
                    if (owner == id)
                    {
                        return {nullptr, true};
                    }
                    if (owner == 0 && vacant == nullptr)
                    {
                        vacant = &slot;
                    }
                }
                if (vacant == nullptr)
                {
                    return {};
                }
                std::uint32_t expected = 0;
                if (vacant->compare_exchange_strong(expected, id,
                                                    std::memory_order_acq_rel, std::memory_order_acquire))
                {
                    return {vacant, false};
                }
            }
            return {};
        }

        static void Leave(Entry entry) noexcept
        {
            if (entry.slot != nullptr)
            {
                entry.slot->store(0, std::memory_order_release);
            }
        }
    };
}
