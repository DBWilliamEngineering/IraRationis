/*
 * @file ComputeBufferView.cs
 * @description Retains the byte interval and storage interpretation declared by a live guest descriptor.
 * @author Damon William
 * @date 2026-12-04
 */

using IraRationis.Shaders.Containers.Models;

namespace IraRationis.Graphics.Resources.Models;

internal readonly record struct ComputeBufferView(GuestBufferRange Range, PipelineResourceShape Shape,
    uint ElementBytes, bool Writable);
