// /*
//  * @file KnownBuild.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Game\Builds\KnownBuild.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

namespace IraRationis.Game.Builds;

public abstract record KnownBuild(
    string Label,
    string Blake3);
