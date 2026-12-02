// SPDX-License-Identifier: GPL-3.0-or-later

namespace IraRationis.Graphics.RootSignatures.Models;

internal readonly record struct RootTableBinding(uint Parameter, uint DescriptorIndex, uint RangeKind);
