// SPDX-License-Identifier: GPL-3.0-or-later
//
// Which block instances of a NIF the reader used (the block audit, `mpk blockuse`). Off unless an audit turns it on; the
// reader marks a block when what it holds reaches the model (a mesh, a texture, a material, a door's keys, a particle
// system, ...), with a short word saying how. A block nothing marks is one the converter drops: each must be explained.
// Per thread, so a parallel audit keeps its files apart.

namespace DaocAssets.Nif;

public static class NifUse
{
    [ThreadStatic] private static Dictionary<int, string>? _used;
    [ThreadStatic] private static Dictionary<int, string>? _dropped;

    /// <summary>Starts recording the blocks the next reads use (on this thread).</summary>
    public static void Begin() => (_used, _dropped) = ([], []);

    /// <summary>Stops recording; each block with how it was used (the first use), or "dropped: why" for one the converter
    /// leaves out on purpose (a far LOD level, ...). A use wins over a drop.</summary>
    public static IReadOnlyDictionary<int, string> End()
    {
        Dictionary<int, string> all = _used ?? [];
        foreach ((int i, string why) in _dropped ?? [])
            all.TryAdd(i, "dropped: " + why);
        (_used, _dropped) = (null, null);
        return all;
    }

    internal static bool On => _used is not null;

    internal static void Mark(int block, string how)
    {
        if (_used is { } u && block >= 0)
            u.TryAdd(block, how);
    }

    /// <summary>A block the converter leaves out on purpose, with the reason.</summary>
    internal static void Drop(int block, string why)
    {
        if (_dropped is { } d && block >= 0)
            d.TryAdd(block, why);
    }
}

public static partial class NifFile
{
    /// <summary>The type of every block in a NIF, by index (the block audit's list of what is there); empty when the file
    /// can't be indexed. 4.x by its inline type strings, 10.1 by its block-type table.</summary>
    public static string[] BlockTypes(ReadOnlySpan<byte> bytes)
    {
        try
        {
            var c = new NifCursor(bytes);
            c.LineString();
            uint packed = c.U32();
            var version = new NifVersion((byte)(packed >> 24), (byte)(packed >> 16), (byte)(packed >> 8), (byte)packed);
            if (version >= V1010)
            {
                Gb10File g = Gamebryo1010.Parse(bytes);
                return [.. g.Types];
            }
            int count = checked((int)c.U32());
            return [.. IndexBlocks4x(bytes, count).Select(b => b.Type)];
        }
        catch (Exception e) when (e is NifFormatException or OverflowException or ArgumentException or IndexOutOfRangeException)
        {
            return [];
        }
    }
}

