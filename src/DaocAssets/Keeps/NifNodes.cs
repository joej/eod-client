// SPDX-License-Identifier: GPL-3.0-or-later
//
// NifFile.ReadNodes: every named node's place, for marker models without geometry (a keep piece's _hookpoints). Kept
// outside Nif/ on purpose: the Makefile reconverts every model when a file there changes, and this reads nothing new
// for them.

using System.Numerics;

namespace DaocAssets.Nif;

public static partial class NifFile
{
    /// <summary>
    /// Every named node's world transform (lower-case names), for models that may have no geometry at all: marker
    /// models such as a keep piece's <c>_hookpoints</c>, whose nodes are the points. <see cref="Read(ReadOnlySpan{byte})"/>
    /// refuses those.
    /// </summary>
    public static IReadOnlyDictionary<string, Matrix4x4> ReadNodes(ReadOnlySpan<byte> bytes)
    {
        var c = new NifCursor(bytes);
        string header = c.LineString();
        if (!header.Contains("File Format", StringComparison.Ordinal))
            throw new NifFormatException($"Not a NIF file (header: '{header}').");
        uint packed = c.U32();
        var version = new NifVersion((byte)(packed >> 24), (byte)(packed >> 16), (byte)(packed >> 8), (byte)packed);
        if (version >= V1010 || version <= V4000)
            return Read(bytes).NodeWorlds;
        int blockCount = checked((int)c.U32());
        return NodeWorlds4x(Parse4x(bytes, version, blockCount));
    }
}
