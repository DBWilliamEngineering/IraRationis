// /*
//  * @file WorkgroupWaveProgress.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Shaders\Compute\Workgroups\WorkgroupWaveProgress.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

namespace IraRationis.Shaders.Compute.Workgroups;

internal readonly record struct WorkgroupWaveProgress(
    int ProgramCounter,
    int Executed,
    bool ScalarCondition);
