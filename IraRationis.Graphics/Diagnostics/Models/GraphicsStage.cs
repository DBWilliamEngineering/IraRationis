// /*
//  * @file GraphicsStage.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Diagnostics\Models\GraphicsStage.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

namespace IraRationis.Graphics.Diagnostics.Models;

internal enum GraphicsStage
{
    PresentX,

    SwapChain,

    WindowSetup,

    SegmentedSubmit,

    SealBoundary,

    PublishWrite,

    GuestWait,

    RecordVertexFetch,

    ExecuteVertexFetch,

    RecordRectangle,

    ExecuteRectangle,

    RecordTexture,

    ExecuteTexture,

    RecordCompute,

    ExecuteCompute,

    UploadTexture,

    UtilitySubmit,

    PresentGap,

    FrameEvent,

    FrameEventLock,

    FrameSleep,

    FrameSchedule,

    FrameStats,

    ClockCalibration,

    MemoryPublication,

    FencePublication,

    GuardedPublication,

    KernelPublication,

    AllocateRectangleUpload,

    DetileTexture,

    SegmentFenceWait,

    UploadFenceWait,

    EmptyPreparationFenceWait,

    StateOnlyMemoryFenceWait,

    LutDispatchFenceWait,

    AllocateUtilityContext,

    TextureSnapshot,

    Count
}
