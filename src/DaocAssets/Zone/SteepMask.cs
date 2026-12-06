// SPDX-License-Identifier: GPL-3.0-or-later
//
// A zone's steep-slope mask: toosteep.pcx in st<NNN>.mpk beside the zone's dat archive (the frontier zones have one).
// 256 x 256, one pixel per 256 x 256 world units of the zone (pixel = zone-local x, y / 256); a non-zero pixel marks a
// cell where the client slows a player walking on a steep slope (WorldView.Steep).

using DaocAssets.Mpk;

namespace DaocAssets.Zone;

public static class SteepMask
{
    /// <summary>The mask of the zone whose dat archive is <paramref name="zoneDatMpk"/>, or null when it has none.</summary>
    public static Pcx? Read(string zoneDatMpk)
    {
        string? dir = Path.GetDirectoryName(Path.GetFullPath(zoneDatMpk));
        string name = Path.GetFileNameWithoutExtension(zoneDatMpk);
        if (dir is null || name.Length < 4 || !name.StartsWith("dat", StringComparison.OrdinalIgnoreCase))
            return null;
        string? st = Directory.EnumerateFiles(dir, "*.mpk")
            .FirstOrDefault(f => Path.GetFileName(f).Equals($"st{name[3..]}.mpk", StringComparison.OrdinalIgnoreCase));
        if (st is null)
            return null;
        using MpkArchive archive = MpkArchive.Open(st);
        MpkEntry? entry = archive.Entries.FirstOrDefault(e => e.Name.Equals("toosteep.pcx", StringComparison.OrdinalIgnoreCase));
        return entry is null ? null : Pcx.Read(archive.Extract(entry));
    }

    /// <summary>
    /// The client's steep-slope rule (daoc-re siege note part 4): the new speed for <paramref name="speed"/> along
    /// <paramref name="heading"/> (0-4095) on ground whose upward unit normal is <paramref name="n"/> (region x, y, z up),
    /// applied only where the mask marks and n.z &lt;= 0.7. d = (sin t, -cos t), r = trunc(100 d.n): above 20 unchanged,
    /// 1-20 speed r / 20, else speed - trunc(n.z / 4 speed). r &gt; 0 is moving uphill (inferred from the heading convention).
    /// </summary>
    public static int Speed(int speed, ushort heading, System.Numerics.Vector3 n)
    {
        double t = heading * 2 * Math.PI / 4096;
        int r = (int)(100 * (Math.Sin(t) * n.X - Math.Cos(t) * n.Y));
        if (r > 20)
            return speed;
        if (r >= 1)
            return speed - (20 - r) * speed / 20;
        return speed - (int)(n.Z * 0.25f * speed);
    }

    /// <summary>Whether the mask marks zone-local (<paramref name="x"/>, <paramref name="y"/>) in world units.</summary>
    public static bool Marks(int width, int height, byte[] pixels, float x, float y)
    {
        int px = (int)MathF.Floor(x / 256f), py = (int)MathF.Floor(y / 256f);
        return px >= 0 && py >= 0 && px < width && py < height && pixels[py * width + px] != 0;
    }
}
