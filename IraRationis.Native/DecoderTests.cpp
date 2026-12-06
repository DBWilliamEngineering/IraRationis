// /*
// * @file DecoderTests.cpp
// * @path D:\Projects\Emulator\IraRationis\IraRationis.Native\DecoderTests.cpp
// * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
// * @author Damon William
// * @date 12-06-2026::16:12:40
// */

#include "InstructionDecoder.h"
#include "AdjacentClzeroBatch.h"
#include <cassert>
#include <cstdio>
using namespace irx;

static void VerifyAdjacentClzeroBatch()
{
    const std::uint8_t loops[] = {
        0x0f, 0x01, 0xfc, 0x48, 0x83, 0xc0, 0x40, 0x4c, 0x39, 0xd0, 0x72, 0xf4,
        0x4c, 0x89, 0xd0, 0x49, 0x81, 0xc2, 0x80, 0, 0, 0,
        0x66, 0x2e, 0x0f, 0x1f, 0x84, 0, 0, 0, 0, 0,
        0x0f, 0x01, 0xfc, 0x48, 0x83, 0xc0, 0x40, 0x4c, 0x39, 0xd0, 0x72, 0xf4
    };
    constexpr unsigned limitRegister = 10;
    constexpr unsigned secondLoopOffset = 32;
    constexpr std::uint64_t firstLimit = 0x1040;
    constexpr std::uint64_t secondLimit = 0x10c0;
    AdjacentClzeroBatch first{};
    first.registerValues[limitRegister] = firstLimit;
    first.endAddress = firstLimit;

    auto merged = first;
    merged.Extend(loops, sizeof(loops), secondLimit, secondLimit);
    assert(merged.lastLoopOffset == secondLoopOffset && merged.endAddress == secondLimit);
    assert(merged.changedRegisters == 1U << limitRegister && merged.registerValues[limitRegister] == secondLimit);

    auto boundary = first;
    boundary.Extend(loops, sizeof(loops), secondLimit - 1, secondLimit);
    assert(boundary.lastLoopOffset == 0 && boundary.endAddress == firstLimit);

    auto truncated = first;
    truncated.Extend(loops, sizeof(loops) - 1, secondLimit, secondLimit);
    assert(truncated.changedRegisters == 0 && truncated.lastLoopOffset == 0);

    auto differentStart = first;
    differentStart.registerValues[limitRegister] += AdjacentClzeroBatch::lineBytes;
    differentStart.Extend(loops, sizeof(loops), secondLimit, secondLimit);
    assert(differentStart.changedRegisters == 0 && differentStart.lastLoopOffset == 0);
}

int main()
{
    const std::uint8_t clzero[] = {0x0f, 0x01, 0xfc};
    const std::uint8_t loop[] = {0x0f, 0x01, 0xfc, 0x48, 0x83, 0xc0, 0x40, 0x4c, 0x39, 0xd0, 0x72, 0xf4};
    const std::uint8_t insert[] = {0xf2, 0x45, 0x0f, 0x79, 0xc1};
    const std::uint8_t rejected[] = {0xf2, 0xf3, 0x0f, 0x78, 0xc1, 0x10, 0x10};
    const std::uint8_t clwb[] = {0x66, 0x0f, 0xae, 0x74, 0x24, 0x08};
    assert(Decode(clzero, sizeof(clzero)).kind == Kind::Clzero);
    assert(Decode(loop, sizeof(loop)).kind == Kind::ClzeroLoop);
    assert(Decode(loop, sizeof(loop)).destination == 10);
    assert(Decode(insert, sizeof(insert)).destination == 8);
    assert(Decode(insert, sizeof(insert)).source == 9);
    assert(Decode(rejected, sizeof(rejected)).kind == Kind::Unknown);
    assert(Decode(clwb, sizeof(clwb)).length == 6);
    assert(Decode(clwb, sizeof(clwb) - 1).kind == Kind::Unknown);
    assert(Extract(0x123456789abcdef0ULL, 8, 16) == 0xbc);
    assert(Insert(UINT64_MAX, 0xab, 8, 8) == 0xffffffffffffabffULL);
    assert(Extract(UINT64_MAX, 0, 0) == UINT64_MAX);
    VerifyAdjacentClzeroBatch();
    std::puts("Instruction decoder and adjacent CLZERO batch contracts passed");
}
