// /*
//  * @file IntegerWorkgroupOperation.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Shaders\Compute\Workgroups\IntegerWorkgroupOperation.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

/*
 * @file IntegerWorkgroupOperation.cs
 * @description Defines the integer and memory operations of a compiled GFX10 workgroup.
 * @author Damon William
 * @date 2026-12-03
 */

namespace IraRationis.Shaders.Compute.Workgroups;

internal enum IntegerWorkgroupOperation : byte
{
    None,

    Ordering,

    GroupBarrier,

    End,

    Branch,

    BranchScalarFalse,

    BranchScalarTrue,

    BranchVectorZero,

    BranchVectorNonzero,

    BranchExecZero,

    MoveScalar,

    MoveScalarPair,

    PopulationCount,

    SaveAndExec,

    AddSignedScalar,

    AndScalar,

    ShiftScalarLeft,

    AndScalarPair,

    OrScalarPair,

    XorScalarPair,

    AndNotScalarPair,

    CompareScalarEqual,

    LoadTableDescriptor,

    LoadConstant,

    LoadConstantQuad,

    MoveVector,

    ReadFirstLane,

    ReadLane,

    NotVector,

    SelectVector,

    MinimumVector,

    ShiftVectorArithmeticRight,

    ShiftVectorLeft,

    AndVector,

    AddVector,

    SubtractVector,

    SubtractVectorReverse,

    AddThreeVectors,

    OrThreeVectors,

    CountLowerLanes,

    CountUpperLanes,

    CompareSignedLess,

    CompareSignedGreater,

    CompareUnsignedLess,

    CompareEqual,

    CompareUnsignedGreater,

    CompareNotEqual,

    CompareUnsignedGreaterOrEqual,

    WriteLocal,

    WriteLocalPair,

    WriteLocalStridedPair,

    AddLocalReturn,

    CompareStoreLocalReturn,

    ReadLocal,

    ReadLocalPair,

    ReadLocalStridedPair,

    LoadBuffer,

    StoreBuffer,

    AtomicBuffer,

    BranchExecNonzero,

    ScalarExtended,

    VectorExtended,

    VectorFloat,

    DppAdd,

    ReadProgramCounter,

    SetProgramCounter,

    ReadImage,

    WriteLane
}
