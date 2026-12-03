// SPDX-License-Identifier: GPL-3.0-or-later
//
// --fallbacks FILE (dev): every time the client falls back, guesses or leaves something out (a texture not found, a model
// that won't load, an entity with no figure, a door with no hinge, ...), one line "kind<TAB>detail" the first time that pair
// happens. Off without the flag. The full audit (item 6) runs it over every zone offline; every line must be explained.

using System.Linq;
using Godot;

namespace EodClient;

public static class Fallbacks
{
    private static readonly string? Path = Init();
    private static readonly System.Collections.Generic.HashSet<string> Seen = new();

    private static string? Init()
    {
        string[] args = OS.GetCmdlineUserArgs();
        int i = System.Array.IndexOf(args, "--fallbacks");
        if (i < 0 || i + 1 >= args.Length)
            return null;
        System.IO.File.WriteAllText(args[i + 1], "kind\tdetail\n");
        return args[i + 1];
    }

    public static bool On => Path is not null;

    public static void Note(string kind, string detail)
    {
        if (Path is null)
            return;
        lock (Seen)
        {
            if (!Seen.Add(kind + "\t" + detail))
                return;
            System.IO.File.AppendAllText(Path, $"{kind}\t{detail}\n");
        }
    }
}
