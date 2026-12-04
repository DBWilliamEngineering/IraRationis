// SPDX-License-Identifier: GPL-3.0-or-later

using IraRationis.Shaders.Compute;

namespace IraRationis.Graphics.Commands.Models;

internal readonly record struct NativeBufferInitializationTarget(
    ulong Handle,
    ulong DescriptorId,
    nint Resource,
    long Generation,
    ulong Address,
    int Bytes);

internal readonly record struct NativeBufferInitializationBoundary(
    NativeBufferInitializationPlan Plan,
    NativeBufferInitializationTarget Structured,
    NativeBufferInitializationTarget Scalar);
