// /*
//  * @file NativeRootBinding.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Shaders\Native\Models\NativeRootBinding.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-02-2026::13:12:45
//  */

/*
 * @file NativeRootBinding.cs
 * @description Records the guest user-data location of a native shader root entry.
 * @author Damon William
 * @date 2026-12-02
 */

namespace IraRationis.Shaders.Native.Models;

public readonly record struct NativeRootBinding(
    uint Kind,
    uint TableDword,
    uint ScalarRegisterCount,
    uint Register,
    byte UserData,
    byte Slot);
