// SPDX-License-Identifier: GPL-3.0-or-later
//
// A player's Catacombs appearance on its figure (roadmap M7b): the character's appearance bytes
// (DaocProtocol CharacterLook: face, hair style and colour, eye colour, skin tone) picked from the
// race's options file, models/fig3_<n>.json, which mpk figures writes from the install's fig3 tables.
// The face sliders and mood drive the head's morph targets by position, and the skin tone tints the head as
// retail does (open question W30). Not yet: tattoos (fig3decalmap), the Vampiir look.

using DaocProtocol.Packets;
using Godot;

namespace EodClient;

public static class FigureLook
{
    /// <summary>The meta on a right-hand weapon model with trail ends: its TRAILBASE and TRAILTIP, in the model's space.</summary>
    public const string TrailMeta = "trail";

    // The worn slots' mesh names: "<slot><n>" (n from 1), "<slot><n>_<k>" for a part's extra shapes.
    private static readonly System.Text.RegularExpressions.Regex WornMesh =
        new(@"^(body|lbody|legs|boots|arms|gloves|cloak)(\d+)(_\d+)?$");

    // The items table (models/cata_items.json), parsed once per path.
    private static readonly System.Collections.Generic.Dictionary<string, System.Text.Json.JsonElement?> Items = new();

    /// <summary>
    /// Dresses a Catacombs figure in worn items (models/cata_items.json, from mpk figures): each item's
    /// slots show the mesh variant it picks, wearing its texture; slots without an item keep the figure's
    /// own (models/fig3_&lt;n&gt;.json "defaults"). The body mesh is 7 for a robe, else the torso item's
    /// extension, else the number in its texture's name. Under body mesh 7 the arms and legs hide and the
    /// gloves and boots take mesh 3; under 8 the arms hide and the gloves take mesh 3 (the client's rule, as
    /// published by OfflineDAoC, GPL-3.0). A cloak shows only when worn and not hidden; with the hood up,
    /// its mesh 2. A variant the race lacks falls back to the default. Each piece wears its item's dye
    /// (<see cref="ItemPaint.Dye"/>, models/colours.json), and a cloak its guild emblem. A bare limb the model marks
    /// as skin (cata_models.json "tint": arms, gloves, legs) takes the character's skin tone; every other part is
    /// white, with retail's figure material (<see cref="Tinted"/>; open question W30). Returns a description for the log.
    /// </summary>
    public static string Dress(Node3D figure, string optionsPath, string itemsPath, string modelsPath, string coloursPath, int model,
        CharacterLook look, System.Collections.Generic.IReadOnlyList<WornItem> worn, bool hoodUp, bool cloakHidden, params string[] dirs)
    {
        if (Options(optionsPath) is not { } o)
            return "";
        System.Text.Json.JsonElement? items = Json(Items, itemsPath);
        // The model's own look (models/cata_models.json): its skin and mesh per slot, before any item.
        System.Text.Json.JsonElement? row = Json(Items, modelsPath) is { } models
            && models.TryGetProperty(model.ToString(System.Globalization.CultureInfo.InvariantCulture), out var r) ? r : null;
        string side = o.TryGetProperty("female", out var fem) && fem.GetBoolean() ? "f" : "m";
        var chosen = new System.Collections.Generic.Dictionary<string, int>();
        var textures = new System.Collections.Generic.Dictionary<string, string>();
        var have = new System.Collections.Generic.Dictionary<string, System.Collections.Generic.HashSet<int>>();
        foreach (var p in o.GetProperty("variants").EnumerateObject())
            have[p.Name] = p.Value.EnumerateArray().Select(x => x.GetInt32()).ToHashSet();
        var tinted = row is { } rt && rt.TryGetProperty("tint", out var tl)
            ? tl.EnumerateArray().Select(x => x.GetString() ?? "").ToHashSet() : [];
        var tones = o.GetProperty("skins");
        Color? skin = look.SkinTone < tones.GetArrayLength() && tones[look.SkinTone] is var st && st.ValueKind == System.Text.Json.JsonValueKind.Array
            ? new Color(st[0].GetSingle(), st[1].GetSingle(), st[2].GetSingle()) : null;
        foreach (var p in (row is { } rd && rd.TryGetProperty("defaults", out var md) ? md : o.GetProperty("defaults")).EnumerateObject())
            chosen[p.Name] = p.Value.GetInt32();
        chosen["cloak"] = 0;
        if (row is { } rs && rs.TryGetProperty("skins", out var skins))
            foreach (var p in skins.EnumerateObject())
                if (p.Name is "body" or "legs" or "boots" or "arms" or "gloves" or "lbody")
                    textures[p.Name] = p.Value.GetString() ?? "";

        bool cloakWorn = false;
        var itemOf = new System.Collections.Generic.Dictionary<string, WornItem>();   // the item that dresses each slot
        foreach (WornItem item in worn)
        {
            if (items is not { } table || !table.TryGetProperty(item.Model.ToString(System.Globalization.CultureInfo.InvariantCulture), out var entry)
                || !entry.TryGetProperty(side, out var pieces))
                continue;
            foreach (var piece in pieces.EnumerateObject())
            {
                string slot = piece.Name;
                int v = piece.Value[0].GetInt32();
                if (slot == "body")
                    v = entry.GetProperty("robe").GetBoolean() ? 7
                        : item.Extension is > 0 and <= 8 ? item.Extension
                        : Math.Max(1, entry.GetProperty("name_variant").GetInt32());
                chosen[slot] = v;
                textures[slot] = piece.Value[1].GetString() ?? "";
                itemOf[slot] = item;
                cloakWorn |= slot == "cloak";
            }
        }
        int body = chosen.GetValueOrDefault("body");
        bool hooded = false;
        if (body == 7) { chosen["arms"] = 0; chosen["legs"] = 0; chosen["gloves"] = 3; chosen["boots"] = 3; }
        else if (body == 8) { chosen["arms"] = 0; chosen["gloves"] = 3; }
        if (!cloakWorn || cloakHidden) chosen["cloak"] = 0;
        else if (hoodUp && have.TryGetValue("cloak", out var cloaks) && cloaks.Contains(2)) { chosen["cloak"] = 2; hooded = true; }
        // A mesh the race lacks: its default (an item on a race without that shape).
        foreach (string slot in chosen.Keys.ToList())
            if (chosen[slot] > 0 && have.TryGetValue(slot, out var h) && !h.Contains(chosen[slot]))
                chosen[slot] = slot == "cloak" ? h.Min() : o.GetProperty("defaults").TryGetProperty(slot, out var d) ? d.GetInt32() : 1;

        var loaded = new System.Collections.Generic.Dictionary<string, ImageTexture?>();
        foreach (Node n in figure.FindChildren("*", "MeshInstance3D", true, false))
        {
            var mi = (MeshInstance3D)n;
            if (hooded && mi.Name.ToString().StartsWith("hair", StringComparison.Ordinal))
                mi.Visible = false;    // the hood covers the hair
            var m = WornMesh.Match(mi.Name.ToString());
            if (!m.Success)
                continue;
            string slot = m.Groups[1].Value;
            mi.Visible = int.Parse(m.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture) == chosen.GetValueOrDefault(slot);
            // From the imported material each time, so a dye or emblem taken off doesn't linger.
            if (!mi.Visible || mi.Mesh?.SurfaceGetMaterial(0) is not BaseMaterial3D original)
                continue;
            ImageTexture? tex = null;
            if (textures.TryGetValue(slot, out string? texName) && !loaded.TryGetValue(texName, out tex))
                loaded[texName] = tex = ModelTexturing.Load(System.IO.Path.GetFileNameWithoutExtension(texName), dirs);
            WornItem? by = itemOf.TryGetValue(slot, out WornItem it) ? it : null;
            if (slot == "cloak" && by?.Emblem is { } emblem && tex is not null)
            {
                mi.MaterialOverride = ItemPaint.Material(coloursPath, tex, emblem, itemLayout: false, Colors.White, dirs);
                continue;
            }
            // Retail's figure material: the item's dye, else the skin tone on a bare limb, else white.
            Color colour = by is { } d ? ItemPaint.Dye(coloursPath, d.Dye) ?? Colors.White
                : skin is { } tone && tinted.Contains(slot) ? tone : Colors.White;
            var mat = (BaseMaterial3D)original.Duplicate();
            if (tex is not null)
                mat.AlbedoTexture = tex;
            Tinted(mat, colour);
            mi.MaterialOverride = ClassicLighting.Wrap(mat);
        }
        return " wearing " + string.Join(" ", chosen.Where(kv => kv.Value > 0)
            .Select(kv => $"{kv.Key} {kv.Value}{(textures.TryGetValue(kv.Key, out string? t) ? $"={t}" : "")}" +
                (itemOf.TryGetValue(kv.Key, out WornItem w) && (w.Emblem is not null || w.Dye > 0)
                    ? w.Emblem is { } e ? $" emblem {e.Logo}/{e.Pattern}/{e.Primary}/{e.Secondary}" : $" dye {w.Dye}" : "")));
    }

    // A part's meshes: "<label>" and "<label>_<k>" for its extra shapes.
    private static bool IsPart(string name, string label) => name == label || name.StartsWith(label + "_", StringComparison.Ordinal);

    // A full helm's meshes on the figure: "fullhelm<i>" (i from 0, objects.csv "Head #"), "fullhelm<i>_<k>" for extra shapes.
    private static readonly System.Text.RegularExpressions.Regex FullHelmMesh = new(@"^fullhelm(\d+)(_\d+)?$");

    // Shows the figure's full helm <paramref name="index"/> in its item's skin and dye, in place of the head (daoc-re
    // 2026-12-10: the helm is a whole-head piece; head and hair hiding is inferred from objects.csv's "Full Helm / Head
    // Swap" column, not yet seen in retail). Null when the figure has no such helm (only 49 of 200 races have them).
    private static string? WearFullHelm(System.Collections.Generic.List<MeshInstance3D> meshes, int index, string? texture, Color dye,
        string[] dirs)
    {
        var helm = meshes.Where(mi => FullHelmMesh.Match(mi.Name.ToString()) is { Success: true } m
            && m.Groups[1].Value == index.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToList();
        if (helm.Count == 0)
            return null;
        Texture2D? swap = texture is not null ? ModelTexturing.Load(System.IO.Path.GetFileNameWithoutExtension(texture), dirs) : null;
        foreach (MeshInstance3D mi in helm)
        {
            mi.Visible = true;
            if (ClassicLighting.Source(mi.Mesh?.SurfaceGetMaterial(0))?.Duplicate() is BaseMaterial3D mat)
            {
                if (swap is not null)
                    mat.AlbedoTexture = swap;
                Tinted(mat, dye);
                mi.MaterialOverride = ClassicLighting.Wrap(mat);
            }
        }
        foreach (MeshInstance3D mi in meshes)
            if (IsPart(mi.Name.ToString(), "head"))
                mi.Visible = false;
        return $"fullhelm{index}" + (texture is not null ? $"={texture}" : "");
    }

    // Item models (models/<nif>.glb), loaded and textured once each, duplicated per figure.
    private static readonly System.Collections.Generic.Dictionary<string, Node3D?> ItemModels = new();

    /// <summary>
    /// Hangs a Catacombs figure's weapons, shield and helm on its skeleton (models/cata_gear.json, from mpk
    /// figures), replacing any it had. A weapon in use goes in the hand by its grip ("Bip01 R Held"; the left
    /// hand and ranged "Bip01 L Held") when <paramref name="drawn"/> (attack mode) or when it doesn't sheathe
    /// (staves, most polearms and bows). Otherwise a sheathable weapon, in use or not, hangs by its belt frame
    /// on the opposite hip (right hand: "Bip01 L Belt") or, two-handed and ranged, by its back frame
    /// ("Bip01 L/R Back"), so a spare two-hander stays on the back while sword and shield are drawn. A shield
    /// in use is on "Bip01 L Shield" either way, an unused one not drawn; the helm on "Bip01 Helmet", hiding
    /// the hair, unless hidden or under a raised hood. Rules as OfflineDAoC (GPL-3.0) published them from the
    /// client. Each wears its dye, and an emblem item (a shield whose base slot is the emblem pattern) its
    /// guild emblem over its own surface (<see cref="ItemPaint"/>). Returns a log description.
    /// </summary>
    public static string Gear(Node3D figure, string optionsPath, string gearPath, string coloursPath, string modelsDir,
        System.Collections.Generic.IReadOnlyList<WornItem> worn, byte activeWeapons, bool helmHidden, bool hoodUp, bool drawn,
        params string[] dirs)
    {
        if (Options(optionsPath) is not { } o || Json(Items, gearPath) is not { } gear
            || figure.FindChildren("*", "Skeleton3D", true, false).FirstOrDefault() is not Skeleton3D skel)
        {
            GD.PrintErr($"[gear] nothing hung: options {Options(optionsPath) is not null}, gear table {Json(Items, gearPath) is not null}, " +
                $"skeleton {figure.FindChildren("*", "Skeleton3D", true, false).Count > 0}");
            return "";
        }
        foreach (Node old in skel.GetChildren())
            if (old.Name.ToString().StartsWith("Gear_", StringComparison.Ordinal))
            {
                skel.RemoveChild(old);
                old.QueueFree();
            }
        string prefix = o.TryGetProperty("prefix", out var pf) ? pf.GetString() ?? "" : "";
        // A full helm taken off: the head back, every full helm hidden (the hair comes back with Apply).
        var figureMeshes = figure.FindChildren("*", "MeshInstance3D", true, false).OfType<MeshInstance3D>().ToList();
        foreach (MeshInstance3D mi in figureMeshes)
            if (FullHelmMesh.IsMatch(mi.Name.ToString()))
                mi.Visible = false;
            else if (IsPart(mi.Name.ToString(), "head"))
                mi.Visible = true;
        (byte? right, byte? left) = WornSlot.Active(activeWeapons);
        var hung = new System.Collections.Generic.List<string>();
        bool helmed = false;
        foreach (WornItem item in worn)
        {
            if (!gear.GetProperty("items").TryGetProperty(item.Model.ToString(System.Globalization.CultureInfo.InvariantCulture), out var entry))
            {
                // Armour pieces are drawn as the figure's own skins, not from this table; a held item or helm should be here.
                if (item.Slot is WornSlot.Helm or (>= WornSlot.RightHand and <= WornSlot.Ranged))
                    Fallbacks.Note("worn item not in the gear table", $"item {item.Model} slot {item.Slot}");
                continue;
            }
            string? nif = null, bone = null, frame = "held";
            string? retexture = null;
            if (item.Slot == WornSlot.Helm && entry.TryGetProperty("full_helm", out var fh) && fh.ValueKind == System.Text.Json.JsonValueKind.Number)
            {
                if (helmHidden || hoodUp)
                    continue;
                if (WearFullHelm(figureMeshes, fh.GetInt32(), entry.TryGetProperty("helm_texture", out var fht) ? fht.GetString() : null,
                        ItemPaint.Dye(coloursPath, item.Dye) ?? Colors.White, dirs) is not { } worn9)
                {
                    Fallbacks.Note("full helm not on this figure", $"item {item.Model}: no fullhelm{fh.GetInt32()} in {prefix}");
                    continue;
                }
                helmed = true;
                hung.Add(worn9 + (item.Dye > 0 ? $" dye {item.Dye}" : ""));
                continue;
            }
            if (item.Slot == WornSlot.Helm)
            {
                if (helmHidden || hoodUp || !entry.GetProperty("helms").TryGetProperty(prefix, out var h))
                    continue;
                (nif, bone) = (h.GetString(), "Bip01 Helmet");
                retexture = entry.TryGetProperty("helm_texture", out var ht) ? ht.GetString() : null;
            }
            else if (item.Slot is >= WornSlot.RightHand and <= WornSlot.Ranged)
            {
                nif = entry.GetProperty("nif").GetString();
                retexture = entry.TryGetProperty("texture", out var tt) ? tt.GetString() : null;
                bool inUse = item.Slot == right || item.Slot == left;
                bool lefty = item.Slot is WornSlot.LeftHand or WornSlot.Ranged;
                if (entry.GetProperty("shield").GetBoolean())
                    bone = inUse ? "Bip01 L Shield" : null;
                else if (inUse && (drawn || !entry.GetProperty("belt").GetBoolean()))
                    bone = lefty ? "Bip01 L Held" : "Bip01 R Held";
                else if (entry.GetProperty("belt").GetBoolean())
                    (bone, frame) = item.Slot switch
                    {
                        WornSlot.RightHand => ("Bip01 L Belt", "belt"),
                        WornSlot.LeftHand => ("Bip01 R Belt", "belt"),
                        WornSlot.TwoHand => ("Bip01 L Back", "back"),
                        _ => ("Bip01 R Back", "back"),
                    };
            }
            if (nif is null || bone is null)
                continue;
            if (skel.FindBone(bone) < 0 || !gear.GetProperty("nifs").TryGetProperty(nif, out var frames)
                || ItemModel(modelsDir, nif, dirs) is not { } template)
            {
                string why = skel.FindBone(bone) < 0 ? $"no bone '{bone}' in {skel.Name}" : $"no model {nif}";
                GD.PrintErr($"[gear] item {item.Model} slot {item.Slot}: {why}");
                Fallbacks.Note("worn item not drawn", $"item {item.Model}: {why}");
                continue;
            }
            var f = frames.GetProperty(frame);
            float F(int i) => f[i].GetSingle();
            var model = (Node3D)template.Duplicate();
            Texture2D? swap = retexture is not null ? ModelTexturing.Load(System.IO.Path.GetFileNameWithoutExtension(retexture), dirs) : null;
            Color dye = ItemPaint.Dye(coloursPath, item.Dye) ?? Colors.White;
            foreach (Node mn in model.FindChildren("*", "MeshInstance3D", true, false))
            {
                if (mn is not MeshInstance3D mmi || mmi.Mesh?.SurfaceGetMaterial(0) is not BaseMaterial3D imported)
                    continue;
                // An emblem item: its base texture is the emblem pattern; the surface is the item's own texture
                // (objects.csv "Apply Texture") or its detail layer, on the third UV set.
                if (imported.ResourceName.StartsWith("cloakpattern", StringComparison.OrdinalIgnoreCase))
                {
                    Texture2D? surface = swap ?? (ModelTexturing.Layer(imported, "detail") is { } detail ? ModelTexturing.Load(detail, dirs) : null);
                    mmi.MaterialOverride = ItemPaint.Material(coloursPath, surface, item.Emblem, itemLayout: true, dye, dirs);
                }
                else if ((swap is not null || dye != Colors.White) && ClassicLighting.Source(mmi.GetActiveMaterial(0))?.Duplicate() is BaseMaterial3D mat)
                {
                    if (swap is not null)
                        mat.AlbedoTexture = swap;
                    mat.AlbedoColor *= dye;
                    mmi.MaterialOverride = ClassicLighting.Wrap(mat);
                }
            }
            model.Transform = new Transform3D(new Basis(new Vector3(F(0), F(1), F(2)), new Vector3(F(3), F(4), F(5)), new Vector3(F(6), F(7), F(8))),
                new Vector3(F(9), F(10), F(11)));
            // A weapon in the right hand with both trail ends: a styled hit draws its trail between them (WorldView.Trails).
            if (bone == "Bip01 R Held" && frames.TryGetProperty("trail", out var tr) && tr.GetArrayLength() == 6)
                model.SetMeta(TrailMeta, new Vector3[] { new(tr[0].GetSingle(), tr[1].GetSingle(), tr[2].GetSingle()),
                    new(tr[3].GetSingle(), tr[4].GetSingle(), tr[5].GetSingle()) });
            var attach = new BoneAttachment3D { Name = $"Gear_{item.Slot}", BoneName = bone };
            skel.AddChild(attach);
            attach.AddChild(model);
            helmed |= item.Slot == WornSlot.Helm;
            hung.Add($"{nif}@{bone}" + (item.Emblem is { } em ? $" emblem {em.Logo}/{em.Pattern}/{em.Primary}/{em.Secondary}" : item.Dye > 0 ? $" dye {item.Dye}" : ""));
        }
        if (helmed)
            foreach (Node n in figure.FindChildren("hair*", "MeshInstance3D", true, false))
                ((MeshInstance3D)n).Visible = false;   // under the helm (its "Helm Hair" squash shapes: W33)
        return hung.Count == 0 ? "" : " holding " + string.Join(" ", hung);
    }

    /// <summary>
    /// The combat idle for the weapon in use (the right hand's: a one-hander, two-hander or bow; else the left's),
    /// by its objects.csv "Combat Stance" (cata_gear.json "stance"): 2 two-hand, 3 polearm, 4 staff, 5 bow,
    /// 6 crossbow, 13 hand to hand, 14 scythe, anything else (and no weapon) the one-hand "combat_idle". The
    /// figures carry these clips from canims.csv (mpk figures).
    /// </summary>
    public static string CombatIdle(string gearPath, System.Collections.Generic.IReadOnlyList<WornItem> worn, byte activeWeapons) =>
        ActiveStance(gearPath, worn, activeWeapons) switch
        {
            2 => "combat_idle_2h", 3 => "combat_idle_pole", 4 => "combat_idle_staff", 5 => "combat_idle_bow",
            6 => "combat_idle_xbow", 13 => "combat_idle_h2h", 14 => "combat_idle_scy", _ => "combat_idle",
        };

    /// <summary>The "Combat Stance" of the weapon in use (see <see cref="CombatIdle"/>), 0 with none.</summary>
    public static int ActiveStance(string gearPath, System.Collections.Generic.IReadOnlyList<WornItem> worn, byte activeWeapons)
    {
        (byte? right, byte? left) = WornSlot.Active(activeWeapons);
        foreach (byte? slot in new[] { right, left })
            if (slot is { } sl && worn.FirstOrDefault(w => w.Slot == sl) is { Model: > 0 } item
                && WeaponStance(gearPath, item.Model) is { } stance)
                return stance;
        return 0;
    }

    /// <summary>The "Combat Stance" of item model <paramref name="model"/> (0: unknown, a shield, or no weapon).</summary>
    public static int Stance(string gearPath, int model) => WeaponStance(gearPath, model) ?? 0;

    // A weapon model's stance; null for an unknown model or a shield.
    private static int? WeaponStance(string gearPath, int model) =>
        model > 0 && Json(Items, gearPath) is { } gear
            && gear.GetProperty("items").TryGetProperty(model.ToString(System.Globalization.CultureInfo.InvariantCulture), out var entry)
            && !entry.GetProperty("shield").GetBoolean()
            ? entry.GetProperty("stance").GetInt32() : null;

    private static Node3D? ItemModel(string modelsDir, string nif, string[] dirs)
    {
        string path = System.IO.Path.Combine(modelsDir, nif + ".glb");
        if (ItemModels.TryGetValue(path, out Node3D? cached))
            return cached;
        Node3D? result = Godot.FileAccess.FileExists(path) ? ModelTexturing.LoadGlb(path, dirs) : null;
        ItemModels[path] = result;
        return result;
    }

    private static System.Text.Json.JsonElement? Json(System.Collections.Generic.Dictionary<string, System.Text.Json.JsonElement?> cache, string path)
    {
        if (!cache.TryGetValue(path, out System.Text.Json.JsonElement? e))
        {
            e = Godot.FileAccess.FileExists(path)
                ? System.Text.Json.JsonDocument.Parse(Godot.FileAccess.GetFileAsString(path)).RootElement : null;
            cache[path] = e;
        }
        return e;
    }

    private static System.Text.Json.JsonElement? Options(string optionsPath)
    {
        if (!Looks.TryGetValue(optionsPath, out System.Text.Json.JsonElement? opts))
        {
            opts = Godot.FileAccess.FileExists(optionsPath)
                ? System.Text.Json.JsonDocument.Parse(Godot.FileAccess.GetFileAsString(optionsPath)).RootElement : null;
            Looks[optionsPath] = opts;
        }
        return opts;
    }
    // Each options file, parsed once (null: missing).
    private static readonly System.Collections.Generic.Dictionary<string, System.Text.Json.JsonElement?> Looks = new();

    /// <summary>
    /// Sets a dressed Catacombs figure's expression to <paramref name="expression"/> (0..8, 4 none), the look's face
    /// sliders and mood kept: the head's morph targets as <see cref="Apply"/> sets them. The Smile and Angry emotes.
    /// </summary>
    public static void SetExpression(Node3D figure, CharacterLook look, int expression)
    {
        int[] sliders = [look.Slider(0), look.Slider(1), look.Slider(2), look.Slider(3), look.Mood];
        foreach (Node n in figure.FindChildren("*", "MeshInstance3D", true, false))
            if (n is MeshInstance3D mi && (mi.Name == "head" || mi.Name.ToString().StartsWith("head_", StringComparison.Ordinal)))
                foreach ((int morph, float weight) in DaocAssets.Figures.CatacombsFigure.MorphWeights(sliders, expression))
                    if (morph < mi.GetBlendShapeCount())
                        mi.SetBlendShapeValue(morph, weight);
    }

    /// <summary>
    /// Dresses a Catacombs figure in a character's appearance (open question W30, retail's reading): the
    /// chosen hair style shows (hair style 0: none; the other styles hide), wearing its colour's texture and
    /// tint; the head wears the chosen face texture with the eye colour texture multiplied over it (white but
    /// for the iris, on the same UVs) and the skin tone; the face sliders and the mood drive the head's morph
    /// targets (<see cref="DaocAssets.Figures.CatacombsFigure.MorphWeights"/>). Materials are per-instance
    /// copies. An index the race doesn't offer keeps the figure's own. <paramref name="optionsPath"/> is the
    /// race's models/fig3_&lt;n&gt;.json (mpk figures); <paramref name="dirs"/> are searched for textures.
    /// Returns a short description for the log ("" if the figure has no options).
    /// </summary>
    public static string Apply(Node3D figure, string optionsPath, CharacterLook look, params string[] dirs)
    {
        if (Options(optionsPath) is not { } o)
            return "";
        static System.Text.Json.JsonElement? Pick(System.Text.Json.JsonElement list, int i) =>
            i >= 0 && i < list.GetArrayLength() && list[i].ValueKind != System.Text.Json.JsonValueKind.Null ? list[i] : null;
        static Color Rgb(System.Text.Json.JsonElement e) => new(e[0].GetSingle(), e[1].GetSingle(), e[2].GetSingle());
        ImageTexture? Tex(System.Text.Json.JsonElement? name) =>
            name?.GetString() is { } n ? ModelTexturing.Load(System.IO.Path.GetFileNameWithoutExtension(n), dirs) : null;

        // Hair styles count from 1 ("hair"[s] is style s + 1); 0 is no hair at all.
        System.Text.Json.JsonElement hairList = o.GetProperty("hair");
        int style = look.Hair == 0 ? -1 : look.Hair <= hairList.GetArrayLength() ? look.Hair - 1 : o.GetProperty("default_hair").GetInt32();
        System.Text.Json.JsonElement? chosen = style >= 0 ? hairList[style] : null;
        string? node = chosen?.GetProperty("node").GetString();
        System.Text.Json.JsonElement? colour = chosen is { } ch ? Pick(ch.GetProperty("colours"), look.HairColour) : null;
        ImageTexture? face = Tex(Pick(o.GetProperty("faces"), look.Face));
        ImageTexture? eyes = Tex(Pick(o.GetProperty("eyes"), look.EyeColour));
        Color? skin = Pick(o.GetProperty("skins"), look.SkinTone) is { } st ? Rgb(st) : null;
        int[] sliders = [look.Slider(0), look.Slider(1), look.Slider(2), look.Slider(3), look.Mood];

        foreach (Node n in figure.FindChildren("*", "MeshInstance3D", true, false))
        {
            var mi = (MeshInstance3D)n;
            string name = mi.Name.ToString();
            if (Part(name, "head"))
            {
                if (ClassicLighting.Source(mi.GetActiveMaterial(0))?.Duplicate() is not BaseMaterial3D m)
                    continue;
                if (face is not null) m.AlbedoTexture = face;
                if (eyes is not null)
                {
                    m.DetailEnabled = true;
                    m.DetailAlbedo = eyes;
                    m.DetailUVLayer = BaseMaterial3D.DetailUV.UV1;
                    m.DetailBlendMode = BaseMaterial3D.BlendModeEnum.Mul;
                }
                if (skin is { } tint)
                    Tinted(m, tint);
                mi.MaterialOverride = ClassicLighting.Wrap(m);
                int shapes = mi.GetBlendShapeCount();
                foreach ((int morph, float weight) in DaocAssets.Figures.CatacombsFigure.MorphWeights(sliders))
                    if (morph < shapes)
                        mi.SetBlendShapeValue(morph, weight);
            }
            else if (name.StartsWith("hair", StringComparison.Ordinal))
            {
                string styleNode = name.Split('_')[0];
                mi.Visible = styleNode == node;
                if (mi.Visible && colour is { } c && ClassicLighting.Source(mi.GetActiveMaterial(0))?.Duplicate() is BaseMaterial3D m)
                {
                    if (Tex(c.GetProperty("tex")) is { } t) m.AlbedoTexture = t;
                    Tinted(m, Rgb(c.GetProperty("tint")));
                    mi.MaterialOverride = ClassicLighting.Wrap(m);
                }
            }
        }
        return $" (face {look.Face}, hair {(node is null ? "none" : look.Hair.ToString(System.Globalization.CultureInfo.InvariantCulture))} " +
            $"colour {look.HairColour}, eyes {look.EyeColour}, skin {look.SkinTone}, sliders {string.Join("", sliders)})";

        static bool Part(string name, string label) => name == label || name.StartsWith(label + "_", StringComparison.Ordinal);
    }

    /// <summary>
    /// Retail's tinted figure material (fixed-function path, open question W30): the tint is the material
    /// colour the lights fall on, plus an untinted 0.12 of the texture as emission, and no specular:
    /// colour = texture × (ambient × tint + Σ light × N·L × tint) + texture × 0.12. A dark tone darkens the
    /// lit texture but never below that glow, so skin stays brown instead of turning red-orange.
    /// </summary>
    public static void Tinted(BaseMaterial3D m, Color tint)
    {
        m.AlbedoColor = tint;
        m.EmissionEnabled = true;
        // Multiply: Godot's Add operator emits (colour + texture) × energy, which with white added a flat 0.12 grey to every
        // figure and washed the armour out (owner, 2026-11-11: "overly gray, less color").
        m.EmissionOperator = BaseMaterial3D.EmissionOperatorEnum.Multiply;
        m.Emission = Colors.White;
        m.EmissionTexture = m.AlbedoTexture;
        m.EmissionEnergyMultiplier = 0.12f;
        m.MetallicSpecular = 0;
    }
}
