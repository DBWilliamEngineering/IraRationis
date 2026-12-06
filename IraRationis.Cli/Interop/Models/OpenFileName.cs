// /*
//  * @file OpenFileName.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Cli\Interop\Models\OpenFileName.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

using System.Runtime.InteropServices;

namespace IraRationis.Cli.Interop.Models;

[StructLayout(layoutKind: LayoutKind.Sequential)]
internal unsafe struct OpenFileName
{
    public uint Size;

    public nint Owner;

    public nint Instance;

    public char* Filter;

    public char* CustomFilter;

    public uint MaxCustomFilter;

    public uint FilterIndex;

    public char* File;

    public uint MaxFile;

    public char* FileTitle;

    public uint MaxFileTitle;

    public char* InitialDirectory;

    public char* Title;

    public uint Flags;

    public ushort FileOffset;

    public ushort FileExtension;

    public char* DefaultExtension;

    public nint CustomData;

    public nint Hook;

    public char* TemplateName;

    public nint Reserved;

    public uint ReservedValue;

    public uint ExtendedFlags;
}
