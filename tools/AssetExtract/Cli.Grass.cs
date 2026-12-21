// SPDX-License-Identifier: GPL-3.0-or-later
//
// mpk grass: a zone's grass tufts (DaocAssets.Zone.Grass; daoc-re RE/114).

using DaocAssets.Mpk;
using DaocAssets.Zone;

internal static partial class Cli
{
    // grass <dat<NNN>.mpk> --library LIBDIR --out DIR: per grass set of the zone (one, or two with grass_defs = 2), the
    // set's maps and the ground heights as DIR/grass.bin (set 1: grass1.bin) and the region's settings for it (zones.dat)
    // as DIR/grass.txt (grass1.txt); the set's table and texture copied to LIBDIR/grass/. A set without its maps (cities,
    // dungeons, some zones) gets neither file (stale ones are removed).
    private static int GrassCmd(string[] args)
    {
        if (args.Length < 2)
            return Usage();
        string datMpk = args[1];
        if (Options.Parse(args, 2, ["--out", "--library"]) is not { } o || o["--out"] is not string outDir || o["--library"] is not string libDir)
            return Usage();
        string Bin(int set) => Path.Combine(outDir, set == 0 ? "grass.bin" : $"grass{set}.bin");
        string Txt(int set) => Path.Combine(outDir, set == 0 ? "grass.txt" : $"grass{set}.txt");
        void Remove(int set)
        {
            if (File.Exists(Bin(set))) File.Delete(Bin(set));
            if (File.Exists(Txt(set))) File.Delete(Txt(set));
        }
        int Nothing(string why)
        {
            Remove(0);
            Remove(1);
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
        int sets = GrassSet.Count(zonesDat, zoneId);

        var fields = new GrassField?[2];
        using (ZoneArchive zone = ZoneArchive.Open(datMpk))
        {
            if (zone.Read("terrain.pcx") is null)
                return Nothing("no terrain");
            var terrain = ZoneTerrain.Read(datMpk);
            for (int s = 0; s < sets; s++)
                fields[s] = GrassField.From(zone, terrain, s);
        }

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

        int written = 0;
        for (int s = 0; s < 2; s++)
        {
            Remove(s);
            if (s >= sets)
                continue;
            if (fields[s] is not GrassField field)
            {
                Console.WriteLine($"grass: zone {zoneId} set {s}: none (no grassmap{(s == 0 ? "" : s)}, densemap{(s == 0 ? "" : s)} or shademap)");
                continue;
            }
            GrassSet set = GrassSet.ForZone(zonesDat, zoneId, s);
            if (Find(set.Csv, false) is not string csvPath || Find(set.Texture, true) is not string texPath)
            {
                Console.WriteLine($"grass: zone {zoneId} set {s}: none (no {set.Csv} or {set.Texture})");
                continue;
            }
            string grassLib = Path.Combine(libDir, "grass");
            Directory.CreateDirectory(grassLib);
            string csvName = Path.GetFileName(csvPath).ToLowerInvariant(), texName = Path.GetFileName(texPath).ToLowerInvariant();
            File.Copy(csvPath, Path.Combine(grassLib, csvName), overwrite: true);
            File.Copy(texPath, Path.Combine(grassLib, texName), overwrite: true);
            Directory.CreateDirectory(outDir);
            File.WriteAllBytes(Bin(s), field.ToBytes());
            File.WriteAllText(Txt(s), (set with { Csv = csvName, Texture = texName }).ToText());
            int tufts = GrassTable.Parse(File.ReadAllText(csvPath, System.Text.Encoding.Latin1)).Count;
            Console.WriteLine($"grass: zone {zoneId} set {s}: {set.Csv} ({tufts} kinds), {texName}, density {set.Density}, maps {field.MapSize}x{field.MapSize}");
            written++;
        }
        if (written == 0)
            Console.WriteLine("grass: none");
        return 0;
    }
}
