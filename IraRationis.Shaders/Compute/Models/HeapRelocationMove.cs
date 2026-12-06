// /*
//  * @file HeapRelocationMove.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Shaders\Compute\Models\HeapRelocationMove.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-03-2026::22:12:50
//  */

/*
 * @file HeapRelocationMove.cs
 * @description Describes validated source, destination and allocation metadata for a relocation.
 * @author Damon William
 * @date 2026-12-03
 */

namespace IraRationis.Shaders.Compute.Models;

internal readonly record struct HeapRelocationMove(
    int Source,
    int Destination,
    int CopyWords,
    int SourceHeader,
    int SourceFooter,
    int DestinationHeader,
    int NextHeader,
    int Location);
