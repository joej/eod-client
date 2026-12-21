// SPDX-License-Identifier: GPL-3.0-or-later
//
// mpk grass: a zone's grass tufts (DaocAssets.Zone.Grass; daoc-re RE/114).

using DaocAssets.Mpk;
using DaocAssets.Zone;

internal static partial class Cli
{
    // grass <dat<NNN>.mpk> --library LIBDIR --out DIR: the zone's grass maps and ground heights as DIR/grass.bin and its
    // region's grass set (zones.dat) as DIR/grass.txt; the set's table and texture copied to LIBDIR/grass/. A zone
    // without grass maps (cities, dungeons, some zones) gets neither file (stale ones are removed).
    private static int GrassCmd(string[] args)
    {
        if (args.Length < 2)
            return Usage();
        string datMpk = args[1];
        if (Options.Parse(args, 2, ["--out", "--library"]) is not { } o || o["--out"] is not string outDir || o["--library"] is not string libDir)
            return Usage();
        string bin = Path.Combine(outDir, "grass.bin"), txt = Path.Combine(outDir, "grass.txt");
        int Nothing(string why)
        {
            if (File.Exists(bin)) File.Delete(bin);
            if (File.Exists(txt)) File.Delete(txt);
            Console.WriteLine($"grass: none ({why})");
            return 0;
        }
        string zoneFolder = Path.GetFileName(Path.GetDirectoryName(Path.GetFullPath(datMpk))!);
        if (!zoneFolder.StartsWith("zone", StringComparison.OrdinalIgnoreCase) || !int.TryParse(zoneFolder.AsSpan(4), out int zoneId))
        {
            Console.Error.WriteLine("grass: point at zones/zoneNNN/datNNN.mpk inside an install.");
            return 2;
        }
        string zonesDir = InstallZonesDir(Path.GetDirectoryName(Path.GetDirectoryName(Path.GetFullPath(datMpk))!)!);
        string zonesMpk = Path.Combine(zonesDir, "zones.mpk");
        if (!File.Exists(zonesMpk))
            return Nothing("no zones.mpk");
        IniFile zonesDat;
        using (MpkArchive zm = MpkArchive.Open(zonesMpk))
            zonesDat = IniFile.Parse(System.Text.Encoding.Latin1.GetString(zm.Extract("zones.dat")));

        GrassField? field;
        using (ZoneArchive zone = ZoneArchive.Open(datMpk))
        {
            if (zone.Read("terrain.pcx") is null)
                return Nothing("no terrain");
            field = GrassField.From(zone, ZoneTerrain.Read(datMpk));
        }
        if (field is null)
            return Nothing("no grassmap, densemap or shademap");
        GrassSet set = GrassSet.ForZone(zonesDat, zoneId);

        // The set's files: zones/textures/ (frontier zones: frontiers/zones/textures/ first); a .tga name takes the
        // same-named .dds when there is one, as for model textures (RE texture lookup, 2026-11-16).
        string[] dirs = [.. new[] { Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(Path.GetFullPath(datMpk))!)!, "textures"),
            Path.Combine(zonesDir, "textures") }.Distinct()];
        string? Find(string name, bool texture)
        {
            foreach (string dir in dirs)
            {
                if (!Directory.Exists(dir))
                    continue;
                foreach (string candidate in texture ? new[] { Path.ChangeExtension(name, ".dds"), name } : [name])
                    if (Directory.EnumerateFiles(dir).FirstOrDefault(f => Path.GetFileName(f).Equals(candidate, StringComparison.OrdinalIgnoreCase)) is string hit)
                        return hit;
            }
            return null;
        }
        if (Find(set.Csv, false) is not string csvPath)
            return Nothing($"no {set.Csv}");
        if (Find(set.Texture, true) is not string texPath)
            return Nothing($"no {set.Texture}");
        string grassLib = Path.Combine(libDir, "grass");
        Directory.CreateDirectory(grassLib);
        string csvName = Path.GetFileName(csvPath).ToLowerInvariant(), texName = Path.GetFileName(texPath).ToLowerInvariant();
        File.Copy(csvPath, Path.Combine(grassLib, csvName), overwrite: true);
        File.Copy(texPath, Path.Combine(grassLib, texName), overwrite: true);

        Directory.CreateDirectory(outDir);
        File.WriteAllBytes(bin, field.ToBytes());
        File.WriteAllText(txt, (set with { Csv = csvName, Texture = texName }).ToText());
        int tufts = GrassTable.Parse(File.ReadAllText(csvPath, System.Text.Encoding.Latin1)).Count;
        Console.WriteLine($"grass: zone {zoneId}: {set.Csv} ({tufts} kinds), {texName}, density {set.Density}, maps {field.MapSize}x{field.MapSize}");
        return 0;
    }
}
