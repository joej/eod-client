// SPDX-License-Identifier: GPL-3.0-or-later
//
// TextFiles: reads a text file from the library. Godot's FileAccess.GetFileAsString takes every file as UTF-8, but the
// tables copied from the install (icons, spells, styles, objects, emotes, hookpoints) are Windows-1252: their en dashes
// came out as U+FFFD with a "Unicode parsing error" each. Valid UTF-8 (our own files) reads as before.
namespace EodClient;

public static class TextFiles
{
    public static string Read(string path) => DaocAssets.InstallFiles.DecodeText(Godot.FileAccess.GetFileAsBytes(path));
}
