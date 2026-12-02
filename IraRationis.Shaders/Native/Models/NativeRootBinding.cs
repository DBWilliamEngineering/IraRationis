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
