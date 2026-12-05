// SPDX-License-Identifier: GPL-3.0-or-later
namespace IraRationis.Shaders.Compute.Workgroups;

internal readonly record struct WorkgroupWaveProgress(int ProgramCounter, int Executed, bool ScalarCondition);
