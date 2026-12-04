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
