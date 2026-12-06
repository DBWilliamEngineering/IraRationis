// /*
//  * @file LocalUserProfile.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.HLE\Runtime\Services\Users\Models\LocalUserProfile.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

namespace IraRationis.HLE.Runtime.Services.Users.Models;

internal sealed record LocalUserProfile(
    ulong LocalId,
    ulong UserId,
    string Gamertag);
