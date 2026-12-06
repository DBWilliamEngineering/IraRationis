// /*
//  * @file InspectCommand.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Cli\Commands\InspectCommand.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

using IraRationis.PE.Models;
using IraRationis.PE.Parsing;

namespace IraRationis.Cli.Commands;

internal static class InspectCommand
{
    public static void Execute(
        byte[] data,
        TextWriter writer)
    {
        var image = PeImage.Parse(data: data);

        writer.WriteLine(
            value:
            $"AMD64 {image.SubsystemName} base=0x{image.ImageBase:X} entry=0x{image.EntryRva:X} size=0x{image.SizeOfImage:X}");

        foreach (var section in image.Sections)
        {
            writer.WriteLine(value: $"section {section.Name} RVA=0x{section.Rva:X} raw=0x{section.FileOffset:X}");
        }

        PrintImports(
            modules: image.Imports,
            label: "import",
            writer: writer);

        PrintImports(
            modules: image.DelayImports,
            label: "delay",
            writer: writer);

        foreach (var export in image.Exports)
        {
            var target = export.Forward ?? $"RVA=0x{export.Rva:X}";

            writer.WriteLine(value: $"export #{export.Ordinal} {export.Name} {target}");
        }

        writer.WriteLine(
            value:
            $"relocations={image.HasRelocations} exceptions={image.HasExceptionTable} loadconfig={image.HasLoadConfig}");

        if (image.Tls is { } tls)
        {
            var callbacks = string.Join(
                separator: ", ",
                values: tls.CallbackRvas.Select(selector: rva => $"0x{rva:X}"));

            writer.WriteLine(value: $"TLS callbacks: {callbacks}");
        }

        if (image.CodeView is { } codeView)
        {
            writer.WriteLine(value: $"PDB {codeView.PdbPath} {codeView.SymbolKey}");
        }
    }

    private static void PrintImports(
        IReadOnlyList<ImportModule> modules,
        string label,
        TextWriter writer)
    {
        // O(m+e) -- We should try and do this in O(m+1)
        foreach (var module in modules)
        {
            foreach (var entry in module.Entries)
            {
                writer.WriteLine(value: $"{label} {module.Dll}!{entry.Symbol} IAT=0x{entry.IatSlotRva:X}");
            }
        }
    }
}
