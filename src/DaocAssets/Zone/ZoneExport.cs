// SPDX-License-Identifier: GPL-3.0-or-later
//
// Owner-run: builds a zone's renderable asset set from the owner's install — converts each model a
// zone's fixtures reference to .glb, gathers their textures, and writes a placement manifest the
// Godot client loads to populate the scene. Output is client-derived content and never enters the
// repo or a release (see CLAUDE.md, "Game client and assets").

using System.Globalization;
using System.Text;
using DaocAssets.Library;
using DaocAssets.Mpk;

namespace DaocAssets.Zone;

/// <summary>Writes a zone placement manifest, populating the shared asset library with its objects.</summary>
public static class ZoneExport
{
    /// <summary>The csvNNN.mpk beside a zone's datNNN.mpk (any case), or null.</summary>
    public static string? CsvArchive(string zoneDatMpk)
    {
        string? dir = Path.GetDirectoryName(Path.GetFullPath(zoneDatMpk));
        string name = Path.GetFileName(zoneDatMpk);
        if (dir is null || name.Length < 4 || !name.StartsWith("dat", StringComparison.OrdinalIgnoreCase))
            return null;
        string want = "csv" + name[3..];
        return Directory.EnumerateFiles(dir).FirstOrDefault(f => Path.GetFileName(f).Equals(want, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>A zone's edge walls: bound.csv from its csv archive, as the client reads it, else from the
    /// dat archive (the two differ in 35 zones of the owner's install; two ship an empty csv archive).</summary>
    public static List<BoundSegment> ReadBounds(string zoneDatMpk, int offsetX, int offsetY)
    {
        using ZoneArchive zone = ZoneArchive.Open(zoneDatMpk);
        return zone.Text("bound.csv") is string csv ? ZoneBounds.Parse(csv, offsetX, offsetY) : [];
    }

    /// <summary>
    /// Reads the zone's fixtures/nifs CSVs from <paramref name="zoneDatMpk"/>, ensures each referenced
    /// model is in the <paramref name="library"/> (converting it once, override-aware), and writes
    /// <c>zone.csv</c> (the placement manifest) into <paramref name="outDir"/>. The manifest names
    /// models by their library glb name; the client resolves them against the library. Returns a
    /// short report. <paramref name="offsetX"/>/<paramref name="offsetY"/> are the zone's region
    /// offset (from the zone table), in region units.
    /// </summary>
    public static ZoneExportReport Export(
        AssetLibrary library, string zoneDatMpk, int offsetX, int offsetY, string outDir, int sizeX = 8, int sizeY = 8,
        TreeClusters? clusters = null)
    {
        ZoneLayout layout;
        (float X, float Y, float Z)? landing = null;
        List<ZoneJump> jumpPoints = [];
        List<ZoneLight> lights = [];
        Pcx? shadow = null;
        // The zone's files as the client reads them: its csv archive first, then its dat archive (ZoneArchive).
        bool dungeon;
        using (ZoneArchive zone = ZoneArchive.Open(zoneDatMpk))
        {
            dungeon = DungeonLayout.IsDungeon(zone.Dat);
            // A tree cluster ("Elm1CL5.nif") is no file: its trees go in its place (TreeClusters).
            ZoneLayout fixtures = ZoneLayout.Read(zone, offsetX, offsetY);
            layout = (clusters ?? TreeClusters.None).Expand(fixtures);
            // The ground shading, darkened under the clusters' trees (ZoneShadow).
            if (ZoneShadow.Read(zone) is Pcx map)
            {
                ZoneShadow.Stamp(map, (clusters ?? TreeClusters.None).ShadowPoints(fixtures).Select(p => (p.X - offsetX, p.Y - offsetY)));
                shadow = map;
            }
            // Its fixed coloured lights (torches, fires, lamps), coloured and sized by the install's LIGHTDEF.CSV.
            if (zone.Text("lights.csv") is string lightRows && ZoneLights.FindDefinitions(zoneDatMpk) is string defs)
                lights = ZoneLights.Parse(lightRows,
                    ZoneLights.WithUberTier(ZoneLights.ParseDefinitions(DaocAssets.InstallFiles.ReadAllText(defs, Encoding.Latin1))), offsetX, offsetY);
            if (zone.Text("zonejump.csv") is string csv)
            {
                jumpPoints = ZoneJumps.Parse(csv, offsetX, offsetY);
                if (ZoneLayout.IsCity(zone.Dat))
                    landing = CityLanding(csv, offsetX, offsetY, (ZoneLayout.CityOrigin.X, ZoneLayout.CityOrigin.Y));
                else if (dungeon)
                    landing = CityLanding(csv, offsetX, offsetY);
            }
        }
        Directory.CreateDirectory(outDir);
        // The zone's edge walls (ZoneBounds): what stops the player walking off the map.
        File.WriteAllText(Path.Combine(outDir, "bounds.csv"), ZoneBounds.ToCsv(ReadBounds(zoneDatMpk, offsetX, offsetY)));
        File.WriteAllText(Path.Combine(outDir, "lights.csv"), ZoneLights.ToCsv(lights));
        string shadowPath = Path.Combine(outDir, "shadow.pgm");
        if (shadow is not null)
            File.WriteAllBytes(shadowPath, ZoneShadow.ToPgm(shadow));
        else if (File.Exists(shadowPath))
            File.Delete(shadowPath);
        // The zone's steep-slope mask (SteepMask; frontier zones only): where walking up a steep slope slows down.
        string steepPath = Path.Combine(outDir, "toosteep.pgm");
        if (SteepMask.Read(zoneDatMpk) is Pcx steep)
            File.WriteAllBytes(steepPath, ZoneShadow.ToPgm(steep));
        else if (File.Exists(steepPath))
            File.Delete(steepPath);
        // The zone's doorways (city gates, dungeon entrances): the client sends their zone point on
        // walking through one (C->S 0x90).
        File.WriteAllText(Path.Combine(outDir, "jumps.csv"), ZoneJumps.ToCsv(jumpPoints));
        // Where play.sh --zone puts the character: a city's middle can be inside a wall or on a roof.
        string landingPath = Path.Combine(outDir, "landing.txt");
        if (landing is { } l)
            File.WriteAllText(landingPath, string.Create(CultureInfo.InvariantCulture, $"{l.X:0} {l.Y:0} {l.Z:0}\n"));
        else if (File.Exists(landingPath))
            File.Delete(landingPath);

        // "On Ground" objects stand on the terrain: their stored Z is stale (Camelot Hills: 546 are 0,
        // the other 975 sit a median 726 units, up to 1,583, below the ground), while objects without
        // the flag match the terrain to within ~40 units. So an On Ground object gets the terrain
        // height under its position; the rest keep their Z (a bridgehouse sits 315 below on purpose).
        // A Z of 0 means the ground too, flag or not: across all 87 outdoor zones 287 unflagged rows
        // have Z = 0, and they are dead trees, coral, catacomb entrances, ant hills and stones. Except
        // at the zone's origin (X = Y = 0): 104 of those rows, in 11 zones, are pieces modelled in zone
        // coordinates (Cothrom Gorge's cliffs, Aegir's Landing, Caer Sidi) and belong exactly there.
        // Lifted onto the ground at the zone's corner they floated up to 200 m in the air (2026-11-03).
        ZoneTerrain? terrain = null;
        try { terrain = ZoneTerrain.Read(zoneDatMpk, sizeX, sizeY); }
        catch (Exception e) when (e is FormatException or InvalidDataException or MpkFormatException or KeyNotFoundException) { }
        int grounded = 0;
        float Z(ZoneFixture f)
        {
            float z = PlacementZ(f, offsetX, offsetY, terrain is null ? null : terrain.HeightAt);
            if (z != f.Z) grounded++;
            return z;
        }

        // A dungeon's pieces load through its nifproxy.csv and texproxy.csv (AssetLibrary.Dungeon), in its own scope.
        if (dungeon)
            library = library.Dungeon(DungeonScope(zoneDatMpk), zoneDatMpk);

        // Ensure each distinct model is in the library (converted once, or an override); the library
        // also gathers each model's textures. Lookups are index-backed — no install scan.
        var glbByNif = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var pathByGlb = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        int converted = 0, missingModel = 0, failed = 0;
        var failures = new List<string>();

        string scoped = dungeon ? DungeonScope(zoneDatMpk) + "/" : "";
        foreach (string nif in layout.Models)
        {
            ModelResult r = library.GetModel(nif);
            // A piece renamed by the dungeon's own tables is stored in its scope, and a piece whose zones/Dnifs copy isn't
            // the install-wide one in models/dnifs/; the Makefile's per-model steps (mpk model, no view) make neither: this
            // step remakes them, so a converter change reaches them too.
            // The same for a zone view's own copies (the tutorial's, whose Tutorial/zones/nifs file differs): tutorial/
            // Nblacksmith kept a glb from 2026-11-25 through two converter changes.
            if (r.GlbPath is not null
                && ((dungeon && (library.ManifestName(r.GlbPath).StartsWith(scoped, StringComparison.OrdinalIgnoreCase) || library.OpensOtherCopy(nif)))
                    || (!dungeon && library.Scope is { } own && library.ManifestName(r.GlbPath).StartsWith(own + "/", StringComparison.OrdinalIgnoreCase))))
                r = library.GetModel(nif, reconvert: true);
            if (r.Origin == AssetOrigin.Failed)
            {
                failed++;
                failures.Add(r.Error!);
                continue;
            }
            if (r.GlbPath is null)
            {
                missingModel++;
                continue;
            }
            glbByNif[nif] = library.ManifestName(r.GlbPath);
            pathByGlb[glbByNif[nif]] = r.GlbPath;
            converted++;
        }

        // Manifest: one line per placement, "glb,x,y,z,angleDeg,scale,collide,tilt,axisX,axisY,axisZ" (ZoneCheck.ReadManifest).
        // Only fixtures whose model converted are written (so the client never references a missing .glb).
        var sb = new StringBuilder();
        sb.Append("glb,x,y,z,angle,scale,collide,tilt,axisx,axisy,axisz\n");
        int placed = 0;
        // Doors (DungeonDoors): each door of each placed dungeon room or prop, or outdoor fixture, by the row it is placed on.
        // A dungeon numbers them by room, an outdoor zone by the fixture's Unique Id; a city's buildings aren't numbered yet.
        var doors = new List<DungeonDoor>();
        var rooms = new StringBuilder("row,room\n");
        var doorsOf = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);
        int zoneNumber = int.TryParse(DungeonScope(zoneDatMpk).AsSpan(4), NumberStyles.Integer, CultureInfo.InvariantCulture, out int zn) ? zn : -1;
        foreach (ZoneFixture f in layout.Fixtures)
        {
            if (!glbByNif.TryGetValue(f.NifName, out string? glb))
                continue;
            if (dungeon && f.Room >= 0 && f.Label.StartsWith("room ", StringComparison.Ordinal))
                rooms.Append(string.Create(CultureInfo.InvariantCulture, $"{placed},{f.Room}\n"));
            int doorGroup = dungeon ? f.Room : f.UniqueId;
            if (doorGroup >= 0 && zoneNumber >= 0)
            {
                if (!doorsOf.TryGetValue(glb, out IReadOnlyList<string>? names))
                    doorsOf[glb] = names = DungeonDoors.InGlb(pathByGlb[glb]);
                foreach (string door in names)
                    if (DungeonDoors.Id(zoneNumber, doorGroup, door) is uint id)
                        doors.Add(new DungeonDoor(id, placed, door, f.X, f.Y, f.Z));
            }
            sb.Append(glb).Append(',')
              .Append(f.X.ToString("0.###", CultureInfo.InvariantCulture)).Append(',')
              .Append(f.Y.ToString("0.###", CultureInfo.InvariantCulture)).Append(',')
              .Append(Z(f).ToString("0.###", CultureInfo.InvariantCulture)).Append(',')
              .Append(f.AngleDeg.ToString(CultureInfo.InvariantCulture)).Append(',')
              .Append(f.Scale.ToString("0.###", CultureInfo.InvariantCulture)).Append(',')
              .Append(f.Collide.ToString(CultureInfo.InvariantCulture)).Append(',')
              .Append(string.Create(CultureInfo.InvariantCulture, $"{f.Tilt:0.######},{f.AxisX:0.######},{f.AxisY:0.######},{f.AxisZ:0.######}"))
              .Append('\n');
            placed++;
        }
        File.WriteAllText(Path.Combine(outDir, "zone.csv"), sb.ToString());
        // A dungeon's rooms: which zone.csv row is which dungeon.place room (rows skip rooms whose piece is missing), for
        // the client's point → room lookup (its water planes go by room).
        string roomsPath = Path.Combine(outDir, "rooms.csv");
        if (rooms.Length > "row,room\n".Length)
            File.WriteAllText(roomsPath, rooms.ToString());
        else if (File.Exists(roomsPath))
            File.Delete(roomsPath);
        string doorsPath = Path.Combine(outDir, "doors.csv");
        if (doors.Count > 0)
            File.WriteAllText(doorsPath, DungeonDoors.ToCsv(doors));
        else if (File.Exists(doorsPath))
            File.Delete(doorsPath);

        return new ZoneExportReport(layout.Fixtures.Count, layout.Models.Count, converted, missingModel, failed, placed)
        {
            Grounded = grounded,
            Doors = doors.Count,
            Failures = failures,
        };
    }

    /// <summary>The distinct models (bare NIF names, first spelling wins) the zone's fixtures place:
    /// what <see cref="Export"/> converts. The Makefile builds one library target per name.</summary>
    public static IReadOnlyList<string> ModelNames(string zoneDatMpk, TreeClusters? clusters = null)
    {
        ZoneLayout layout;
        ModelProxy proxy = ModelProxy.Empty;
        using (ZoneArchive zone = ZoneArchive.Open(zoneDatMpk))
        {
            layout = (clusters ?? TreeClusters.None).Expand(ZoneLayout.Read(zone, 0, 0));
            // A dungeon's pieces are loaded under their nifproxy.csv names (zone 079's originals aren't in the install).
            if (DungeonLayout.IsDungeon(zone.Dat))
                proxy = ModelProxy.FromZoneArchive(zoneDatMpk);
        }
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var names = new List<string>();
        foreach (string nif in layout.Models.Select(proxy.Apply))
        {
            string bare = nif[(nif.LastIndexOfAny(['/', '\\']) + 1)..];
            if (seen.Add(bare))
                names.Add(bare);
        }
        return names;
    }

    private static string ReadMember(MpkArchive mpk, string name)
    {
        if (!mpk.TryGetEntry(name, out MpkEntry entry))
            throw new MpkFormatException($"Zone archive has no member '{name}'.");
        return Encoding.Latin1.GetString(mpk.Extract(entry));
    }

    /// <summary>The library scope a dungeon's renamed pieces and textures are stored in: "zone" and the archive's digits
    /// (dat060.mpk: zone060), as <c>mpk model --dungeon</c> names it.</summary>
    public static string DungeonScope(string zoneDatMpk) =>
        "zone" + new string(Path.GetFileNameWithoutExtension(zoneDatMpk).Where(char.IsAsciiDigit).ToArray());

    /// <summary>
    /// A landing spot in a capital city or a dungeon: its first doorway. <c>ZONEJUMP.csv</c> rows are "id, target,
    /// x1, y1, x2, y2, z1, z2, zone": a doorway line (zone-local, the same frame the city's NPCs
    /// confirm for its pieces; see ZoneLayout.ParseCity) from floor (z1) to top (z2) that
    /// leads out of the city. The spot is the doorway's middle, 1 m above its floor (so a ray looking
    /// for the floor starts under the arch). Region-global; null if no row parses.
    /// </summary>
    /// <remarks>With <paramref name="inside"/> (region X, Y of a point inside, e.g. a city's origin) the spot steps
    /// <see cref="LandingStep"/> units off the doorway line toward it: on the line itself any first step went through the
    /// gate (Camelot, owner 2026-12-02). Without it (dungeons) the dungeon check moves the spot clear of the doorways.</remarks>
    public static (float X, float Y, float Z)? CityLanding(string zoneJumpCsv, int offsetX, int offsetY, (float X, float Y)? inside = null)
    {
        foreach (string raw in zoneJumpCsv.Split('\n'))
        {
            string[] c = raw.Trim().Split(',');
            if (c.Length < 8) continue;
            float[] v = new float[6];
            bool ok = true;
            for (int k = 0; k < 6; k++)
                ok &= float.TryParse(c[2 + k], NumberStyles.Float, CultureInfo.InvariantCulture, out v[k]);
            if (!ok)
                continue;
            float mx = offsetX + (v[0] + v[2]) / 2, my = offsetY + (v[1] + v[3]) / 2;
            if (inside is { } p)
            {
                // The doorway's normal (perpendicular to x1,y1 → x2,y2), turned to face the inside point.
                float dx = v[2] - v[0], dy = v[3] - v[1], len = MathF.Sqrt(dx * dx + dy * dy);
                if (len > 0)
                {
                    float nx = -dy / len, ny = dx / len;
                    if (nx * (p.X - mx) + ny * (p.Y - my) < 0)
                        (nx, ny) = (-nx, -ny);
                    (mx, my) = (mx + nx * LandingStep, my + ny * LandingStep);
                }
            }
            return (mx, my, v[4] + 40);
        }
        return null;
    }

    /// <summary>How far inside a city's gate its landing spot is, region units.</summary>
    public const float LandingStep = 200;

    /// <summary>
    /// A placement's height: the terrain under it (<paramref name="groundAt"/>, zone-local X and Y) when
    /// it is flagged On Ground or stored at Z = 0, except a piece at the zone's origin, which is modelled
    /// in zone coordinates and keeps its Z (see the rule's notes where it is used).
    /// </summary>
    internal static float PlacementZ(ZoneFixture f, int offsetX, int offsetY, Func<float, float, float>? groundAt)
    {
        bool zoneSpacePiece = f.X == offsetX && f.Y == offsetY;
        if (groundAt is null || !(f.OnGround || (f.Z == 0 && !zoneSpacePiece)))
            return f.Z;
        return groundAt(f.X - offsetX, f.Y - offsetY);
    }
}

/// <summary>Summary of a zone export run.</summary>
public readonly record struct ZoneExportReport(
    int Fixtures, int Models, int Converted, int MissingModel, int Failed, int Placed)
{
    /// <summary>Placements stood on the terrain because they are flagged "On Ground".</summary>
    public int Grounded { get; init; }
    /// <summary>Doors written to doors.csv (a dungeon's).</summary>
    public int Doors { get; init; }
    /// <summary>Models whose conversion threw (converter bugs), one line each.</summary>
    public IReadOnlyList<string> Failures { get; init; } = [];
}
