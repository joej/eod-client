// SPDX-License-Identifier: GPL-3.0-or-later
//
// WorldView: keep hookpoints (work list B12), as the retail client does them (keep-hookpoint note):
// - Shift+left-click on a keep piece sends C→S 0x6F (response 1); the server answers S→C 0x65 with the piece's free
//   hookpoint ids. One 0x6F a second.
// - A marker stands at each free hookpoint, tinted by type in retail's colours: combatant (1–31) red, amenity (33+)
//   blue, small siege (65+) spring green, large siege (97+) green, oil (129+) yellow, siege tower (161+) purple. The
//   points are the piece's "_hookpoints" model nodes (library/keeps/hookpoints.csv, `make keeps`), in the piece model's space.
// - A right click on a marker sends 0x6F (response 2, the id); the server answers 0x65 (no ids) and S→C 0x63, the store:
//   what can be bought there and the price. BUY sends C→S 0x64 (keep, component, hookpoint, row, currency).
// Ours: the marker (a flat tinted ring 64 units across; retail's is the ground-target circle, items.csv 544), the store
// window (retail's isn't known), gold as the currency, markers cleared by a new 0x65 or leaving the keep's region.
// Not built: Shift+right-click (0x6F response 0 → 0x61, the keep window), the healer and interior hookpoints (no id range
// known), a Modern presentation (labels, a list per piece; keep-hookpoint note's suggestions).

using System.Linq;
using DaocProtocol.Packets;
using Godot;

namespace EodClient;

public partial class WorldView
{
    private const uint MarkerLayer = 1 << 6;   // collision layer 7: hookpoint markers, for their clicks only
    private Dictionary<string, Dictionary<int, Vector3>>? _hookpointTable;   // glb → id → point in the model's space
    private readonly List<Node3D> _hookpointMarkers = [];
    private double _lastKeepInteractAt = -10;
    private HudWindow? _storeWindow;
    private ItemList? _storeList;
    private Label? _storeTitle;
    private HookpointStore? _store;

    private Dictionary<string, Dictionary<int, Vector3>> HookpointTable()
    {
        if (_hookpointTable is not null)
            return _hookpointTable;
        _hookpointTable = new(System.StringComparer.OrdinalIgnoreCase);
        string path = (_libraryPath ?? "").PathJoin("keeps").PathJoin("hookpoints.csv");
        if (!Godot.FileAccess.FileExists(path))
            return _hookpointTable;
        foreach (string line in Godot.FileAccess.GetFileAsString(path).Split('\n').Skip(1))
        {
            string[] f = line.Trim().Split(',');
            if (f.Length < 6 || !int.TryParse(f[1], out int id))
                continue;
            static float F(string v) => float.Parse(v, System.Globalization.CultureInfo.InvariantCulture);
            if (!_hookpointTable.TryGetValue(f[0], out var points))
                _hookpointTable[f[0]] = points = [];
            points[id] = new Vector3(F(f[3]), F(f[4]), F(f[5]));
        }
        Log.Print($"[keeps] hookpoints for {_hookpointTable.Count} piece models");
        return _hookpointTable;
    }

    // Retail's marker colours by type (siege note part 2, question 13).
    private static Color HookpointTint(int id) => id switch
    {
        < 32 => new Color(1f, 0f, 0f),                          // combatant 0xffff0000
        < 64 => new Color(0f, 0f, 1f),                          // amenity 0xff0000ff
        < 96 => Color.Color8(0, 255, 128),                      // small siege 0xff00ff80
        < 128 => new Color(0f, 1f, 0f),                         // large siege 0xff00ff00
        < 160 => new Color(1f, 1f, 0f),                         // oil 0xffffff00
        _ => Color.Color8(0x99, 0x33, 0x99),                    // siege tower 0xff993399
    };

    // The keep piece under a screen point: (keep id, component id) from the piece model's tags.
    private (ushort Keep, ushort Component)? PickKeepPiece(Vector2 screen)
    {
        Vector3 from = _camera.ProjectRayOrigin(screen);
        var ray = PhysicsRayQueryParameters3D.Create(from, from + _camera.ProjectRayNormal(screen) * 400f);
        ray.CollisionMask = ~NotSolid;
        Godot.Collections.Dictionary hit = GetWorld3D().DirectSpaceState.IntersectRay(ray);
        for (Node? n = hit.Count > 0 ? hit["collider"].AsGodotObject() as Node : null; n is not null; n = n.GetParent())
            if (n.HasMeta("keep_id"))
                return ((ushort)n.GetMeta("keep_id").AsInt32(), (ushort)n.GetMeta("component_id").AsInt32());
        return null;
    }

    private (ushort Keep, ushort Component, ushort Id)? PickHookpoint(Vector2 screen)
    {
        if (_hookpointMarkers.Count == 0)
            return null;
        Vector3 from = _camera.ProjectRayOrigin(screen);
        var ray = PhysicsRayQueryParameters3D.Create(from, from + _camera.ProjectRayNormal(screen) * 400f);
        ray.CollisionMask = MarkerLayer;
        Godot.Collections.Dictionary hit = GetWorld3D().DirectSpaceState.IntersectRay(ray);
        if (hit.Count == 0 || hit["collider"].AsGodotObject() is not Node c || !c.HasMeta("hookpoint"))
            return null;
        Vector3I h = c.GetMeta("hookpoint").AsVector3I();
        return ((ushort)h.X, (ushort)h.Y, (ushort)h.Z);
    }

    private bool KeepInteractLocked()
    {
        if (_seconds - _lastKeepInteractAt < 1)
            return true;
        _lastKeepInteractAt = _seconds;
        return false;
    }

    // Shift+left-click on a piece: ask for its free hookpoints.
    private bool HookpointClick(Vector2 at)
    {
        if (!Input.IsKeyPressed(Key.Shift) || PickKeepPiece(at) is not var (keep, component) || _session is not { } session)
            return false;
        if (!KeepInteractLocked())
        {
            Log.Print($"[keeps] hookpoints of keep {keep} component {component}");
            _ = Send(() => session.KeepComponentInteractAsync(keep, component, KeepComponentInteract.ShowHookpoints), "keep hookpoints");
        }
        return true;
    }

    // A right click on a marker: ask for its store.
    private bool HookpointInteract(Vector2 at)
    {
        if (PickHookpoint(at) is not var (keep, component, id) || _session is not { } session)
            return false;
        if (!KeepInteractLocked())
        {
            Log.Print($"[keeps] store of hookpoint {id} (keep {keep} component {component})");
            _ = Send(() => session.KeepComponentInteractAsync(keep, component, KeepComponentInteract.SelectHookpoint, id), "hookpoint store");
        }
        return true;
    }

    // S→C 0x65: the free hookpoints (none: the answer to a selection, before its 0x63).
    private void OnKeepHookpoints(KeepHookpoints h)
    {
        Log.Print($"[keeps] keep {h.KeepId} component {h.ComponentId}: free [{string.Join(", ", h.Free)}]");
        if (h.Free.Count == 0)
            return;
        ClearHookpointMarkers();
        if (!_keeps.TryGetValue(h.KeepId, out Keep? keep) || !keep.Nodes.TryGetValue(h.ComponentId, out Node3D? piece)
            || !piece.HasMeta("glb") || !HookpointTable().TryGetValue(piece.GetMeta("glb").AsString(), out var points))
        {
            Log.Print("[keeps] no piece or hookpoint table for it");
            return;
        }
        foreach (byte id in h.Free)
            if (points.TryGetValue(id, out Vector3 p))
                _hookpointMarkers.Add(AddHookpointMarker(piece, p, h.KeepId, h.ComponentId, id));
        if (_hookpointMarkers.Count > 0)
        {
            (float x, float y, float z) = ToRegion(_hookpointMarkers[0].GlobalPosition);
            Log.Print(System.FormattableString.Invariant($"[keeps] {_hookpointMarkers.Count} markers; the first at {x:0} {y:0} {z:0}"));
        }
    }

    private Node3D AddHookpointMarker(Node3D piece, Vector3 at, ushort keep, ushort component, int id)
    {
        float r = 32 * RegionMetresPerUnit;
        var marker = new Node3D { Name = $"hookpoint{id}", Position = at + Vector3.Up * 0.05f };
        var ring = new MeshInstance3D
        {
            Mesh = new TorusMesh { InnerRadius = r * 0.75f, OuterRadius = r, Rings = 24, RingSegments = 6 },
            Scale = new Vector3(1, 0.15f, 1),
            MaterialOverride = new StandardMaterial3D
            {
                AlbedoColor = HookpointTint(id), ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            },
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
        };
        marker.AddChild(ring);
        var body = new StaticBody3D { CollisionLayer = MarkerLayer, CollisionMask = 0 };
        body.SetMeta("hookpoint", new Vector3I(keep, component, id));
        body.AddChild(new CollisionShape3D { Shape = new CylinderShape3D { Radius = r, Height = 0.3f } });
        marker.AddChild(body);
        piece.AddChild(marker);
        return marker;
    }

    private void ClearHookpointMarkers()
    {
        foreach (Node3D m in _hookpointMarkers)
            if (IsInstanceValid(m))
                m.QueueFree();
        _hookpointMarkers.Clear();
    }

    // ----- the store (S→C 0x63) -----

    private void BuildStoreWindow(CanvasLayer overlay)
    {
        float s = UiScale;
        var w = new HudWindow("hookpoint_store", new Vector2(300, 250), s, screen => new Vector2(screen.X / 2 - 150, 140)) { Visible = false };   // (ours)
        _storeTitle = w.Label(new Vector2(0, 2), new Vector2(300, 16), 11, centred: true);
        w.Arrow("✕", new Vector2(283, 2), new Vector2(15, 14), () => w.Visible = false);
        _storeList = Styled(new ItemList(), w, s, new Vector2(10, 22), new Vector2(280, 196));
        w.Button("BUY", new Vector2(120, 225), 60, BuyFromStore);
        _storeWindow = w;
        overlay.AddChild(w);
        if (_store is HookpointStore open)
            OnHookpointStore(open);
    }

    private void OnHookpointStore(HookpointStore st)
    {
        Log.Print($"[keeps] store of hookpoint {st.HookpointId}: {string.Join(", ", st.Items.Select(i => $"{i.Index} {i.Name} {i.Price}"))}");
        _store = st;
        if (_storeWindow is null || !IsInstanceValid(_storeWindow))
            return;
        _storeTitle!.Text = $"Hookpoint {st.HookpointId}";
        _storeList!.Clear();
        // Retail skips rows with an empty name, lists at most 30, and cuts names at 48 bytes (re86 family D addendum).
        foreach (HookpointItem item in st.Items.Where(i => i.Name.Length > 0).Take(30))
        {
            string name = item.Name.Length > 48 ? item.Name[..48] : item.Name;
            int row = _storeList.AddItem($"{name} [{CoinText((long)item.Price * 10000)}]");
            _storeList.SetItemMetadata(row, (int)item.Index);
        }
        _storeWindow.Visible = true;
    }

    private void BuyFromStore()
    {
        if (_store is not HookpointStore st || _storeList?.GetSelectedItems() is not { Length: > 0 } sel || _session is not { } session)
            return;
        var row = (ushort)_storeList.GetItemMetadata(sel[0]).AsInt32();
        Log.Print($"[keeps] buy row {row} at hookpoint {st.HookpointId}");
        _ = Send(() => session.BuyHookpointAsync(st.KeepId, st.ComponentId, st.HookpointId, row), "hookpoint buy");
        _storeWindow!.Visible = false;
    }

    // --hookpoint-demo (offline, with --keeps): the keep piece nearest the camera that has hookpoints shows its markers, and
    // a made-up store opens (layout check only).
    private void HookpointDemo()
    {
        var nearest = _keeps.Values.SelectMany(k => k.Nodes.Select(n => (Keep: k, Component: n.Key, Piece: n.Value)))
            .Where(p => p.Piece.HasMeta("glb") && HookpointTable().ContainsKey(p.Piece.GetMeta("glb").AsString()))
            .OrderBy(p => p.Piece.GlobalPosition.DistanceTo(_camera.GlobalPosition)).FirstOrDefault();
        if (nearest.Piece is null)
        {
            Log.Print("[keeps] --hookpoint-demo: no keep piece with hookpoints");
            return;
        }
        var points = HookpointTable()[nearest.Piece.GetMeta("glb").AsString()];
        OnKeepHookpoints(new KeepHookpoints(nearest.Keep.Info.KeepId, nearest.Component, 0, points.Keys.Select(k => (byte)k).ToArray()));
        OnHookpointStore(new HookpointStore(nearest.Keep.Info.KeepId, nearest.Component, (ushort)points.Keys.First(),
            [new HookpointItem(0, 0, 10, 0, "guard archer"), new HookpointItem(1, 0, 25, 0, "ballista")]));
    }
}
