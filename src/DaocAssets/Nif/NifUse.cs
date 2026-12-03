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

    /// <summary>Starts recording the blocks the next reads use (on this thread).</summary>
    public static void Begin() => _used = [];

    /// <summary>Stops recording; each used block index with how it was used (the first use).</summary>
    public static IReadOnlyDictionary<int, string> End()
    {
        Dictionary<int, string> used = _used ?? [];
        _used = null;
        return used;
    }

    internal static bool On => _used is not null;

    internal static void Mark(int block, string how)
    {
        if (_used is { } u && block >= 0)
            u.TryAdd(block, how);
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

