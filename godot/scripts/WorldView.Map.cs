// SPDX-License-Identifier: GPL-3.0-or-later
//
// WorldView: the map window (M; roadmap M9, asked for by the owner 2026-11-07 to get about for testing). It
// shows the client's own map pictures from the user's install (`make maps`: ui/maps into <library>/maps): the
// zone you are in (z<NNN>.dds, the whole zone on 256 x 256), or the region (r<NNN>.dds, each zone's square
// placed by regions.dat), with an arrow where you stand and which way you face, and the zone's description.
// A click on either map runs you there (auto-run in a straight line, as a player would: the server sees
// ordinary running); a movement key, Esc on the map or another click stops or changes it.
// Areas (areas.dat): inside a city or dungeon with a map of its own (z<NNN>_<nn>.dds; a part of the zone, by place and,
// for some, height), the zone view shows that map with the area's name and description. The region view shows the
// region's description (regions.dat region_desc). Ours: the area map shown by itself when you are inside it, and the
// Area/Zone button to switch (retail's choice of picture isn't known).

using DaocAssets.Zone;
using DaocProtocol.World;
using Godot;

namespace EodClient;

public partial class WorldView
{
    private const int MapSize = 512;            // on screen; the pictures are 256 x 256
    private PanelContainer _mapWindow = null!;
    private TextureRect _mapPicture = null!;
    private MapMarks _mapMarks = null!;
    private Label _mapTitle = null!, _mapDesc = null!, _mapWhere = null!;

    // DAoC headings: 0 south, 1024 west, 2048 north, 3072 east (4096 a full turn).
    private static string Compass(ushort heading) =>
        new[] { "S", "SW", "W", "NW", "N", "NE", "E", "SE" }[(int)Mathf.PosMod(Mathf.Round(heading / 512f), 8)];
    private Button _mapSwitch = null!;
    private bool _mapRegion;                    // showing the region map (else the zone's)
    private IReadOnlyList<RegionMap>? _regionMaps;
    private ushort _mapShownZone = ushort.MaxValue;
    private IReadOnlyDictionary<int, IReadOnlyList<MapArea>>? _mapAreas;
    private IReadOnlyDictionary<int, string>? _regionDescs;
    private MapArea? _mapArea;                  // the area whose map is shown (null: the zone's or region's)
    private MapArea? _mapAreaHere;              // the area you are in, whether shown or not
    private bool _mapZoneChosen;                // inside an area, the player switched to the zone map
    private Button _mapAreaSwitch = null!;

    private string? MapsDir => _libraryPath is string lib && System.IO.File.Exists(System.IO.Path.Combine(lib, "maps", "regions.dat"))
        ? System.IO.Path.Combine(lib, "maps") : null;

    private void BuildMapWindow(CanvasLayer overlay)
    {
        _mapWindow = new PanelContainer { Visible = false };
        _mapWindow.AddThemeStyleboxOverride("panel", new StyleBoxFlat
        {
            BgColor = new Color(0.08f, 0.09f, 0.11f, 0.94f), BorderColor = new Color(0.55f, 0.85f, 1f, 0.5f),
            BorderWidthLeft = 1, BorderWidthTop = 1, BorderWidthRight = 1, BorderWidthBottom = 1,
            ContentMarginLeft = 12, ContentMarginTop = 10, ContentMarginRight = 12, ContentMarginBottom = 10,
            CornerRadiusTopLeft = 4, CornerRadiusTopRight = 4, CornerRadiusBottomLeft = 4, CornerRadiusBottomRight = 4,
        });
        _mapWindow.SetAnchorsPreset(Control.LayoutPreset.Center);
        _mapWindow.Position = new Vector2(-(MapSize + 24) / 2f, -(MapSize + 140) / 2f);
        var box = new VBoxContainer();
        var top = new HBoxContainer();
        _mapTitle = new Label { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        _mapSwitch = new Button { Text = "Region", FocusMode = Control.FocusModeEnum.None };
        _mapSwitch.Pressed += () => { _mapRegion = !_mapRegion; _mapShownZone = ushort.MaxValue; RefreshMap(); };
        var close = new Button { Text = "Close (M)", FocusMode = Control.FocusModeEnum.None };
        close.Pressed += () => _mapWindow.Visible = false;
        _mapAreaSwitch = new Button { Text = "Zone", FocusMode = Control.FocusModeEnum.None, Visible = false };
        _mapAreaSwitch.Pressed += () => { _mapZoneChosen = !_mapZoneChosen; _mapShownZone = ushort.MaxValue; RefreshMap(); };
        BoxButton(_mapAreaSwitch);
        BoxButton(_mapSwitch);
        BoxButton(close);
        top.AddChild(_mapTitle);
        top.AddChild(_mapAreaSwitch);
        top.AddChild(_mapSwitch);
        top.AddChild(close);
        // Dragged by its title row, as retail's map window moves (owner 2026-12-02).
        top.MouseFilter = Control.MouseFilterEnum.Stop;
        top.GuiInput += e =>
        {
            if (e is InputEventMouseMotion { ButtonMask: MouseButtonMask.Left } m)
                _mapWindow.Position += m.Relative;
        };
        box.AddChild(top);
        var frame = new Control { CustomMinimumSize = new Vector2(MapSize, MapSize) };
        _mapPicture = new TextureRect
        {
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.Scale,
            Size = new Vector2(MapSize, MapSize), MouseFilter = Control.MouseFilterEnum.Stop,
        };
        _mapPicture.GuiInput += OnMapClicked;
        _mapMarks = new MapMarks { Size = new Vector2(MapSize, MapSize), MouseFilter = Control.MouseFilterEnum.Ignore };
        frame.AddChild(_mapPicture);
        frame.AddChild(_mapMarks);
        box.AddChild(frame);
        _mapDesc = new Label
        {
            AutowrapMode = TextServer.AutowrapMode.WordSmart, CustomMinimumSize = new Vector2(MapSize, 0),
            Modulate = new Color(1, 1, 1, 0.75f),   // whole: four lines cut Caer Stamford's off mid-sentence (owner 2026-12-02)
        };
        box.AddChild(_mapDesc);
        _mapWhere = new Label { Modulate = new Color(1, 1, 1, 0.75f) };
        box.AddChild(_mapWhere);
        box.AddChild(new Label
        {
            Text = "Click the map to run there; a movement key stops.", Modulate = new Color(0.55f, 0.85f, 1f, 0.8f),
        });
        _mapWindow.AddChild(box);
        overlay.AddChild(_mapWindow);
    }

    private void ToggleMap()
    {
        _mapWindow.Visible = !_mapWindow.Visible;
        _mapShownZone = ushort.MaxValue;
        if (_mapWindow.Visible)
            RefreshMap();
    }

    // The picture for where you are; called when the window opens, when you change zone, and on the switch.
    private void RefreshMap()
    {
        string? dir = MapsDir;
        Zone zone = _world.Zone;
        ushort region = _world.Position.RegionId;
        _regionMaps ??= dir is null ? [] : MapLayout.Parse(System.IO.File.ReadAllText(System.IO.Path.Combine(dir, "regions.dat"),
            System.Text.Encoding.Latin1));
        RegionMap? layout = _regionMaps.FirstOrDefault(m => m.Region == region);
        bool hasRegion = dir is not null && layout is not null && System.IO.File.Exists(System.IO.Path.Combine(dir, $"r{region:D3}.dds"));
        _mapSwitch.Visible = hasRegion;
        if (!hasRegion)
            _mapRegion = false;
        _mapSwitch.Text = _mapRegion ? "Zone" : "Region";
        _mapAreaHere = dir is null ? null : AreaHere(dir);
        bool hasArea = !_mapRegion && _mapAreaHere is not null && System.IO.File.Exists(System.IO.Path.Combine(dir!, _mapAreaHere.Picture + ".dds"));
        _mapArea = hasArea && !_mapZoneChosen ? _mapAreaHere : null;
        _mapAreaSwitch.Visible = hasArea;
        _mapAreaSwitch.Text = _mapArea is null ? "Area" : "Zone";
        string stem = _mapArea?.Picture ?? (_mapRegion ? $"r{region:D3}" : $"z{zone.Id:D3}");
        _mapPicture.Texture = dir is null ? null : ModelTexturing.Load(stem, dir) ?? ModelTexturing.Load("no_map", dir);
        _mapTitle.Text = _mapArea is MapArea a ? (a.Name.Length > 0 ? a.Name : zone.Name) : _mapRegion ? RegionName(region) : $"{zone.Name} (zone {zone.Id})";
        _regionDescs ??= dir is null ? new Dictionary<int, string>() : MapLayout.RegionDescriptions(
            System.IO.File.ReadAllText(System.IO.Path.Combine(dir, "regions.dat"), System.Text.Encoding.Latin1));
        _mapDesc.Text = dir is null ? "No maps converted: run make maps."
            : _mapArea is MapArea shown ? shown.Description
            : _mapRegion ? _regionDescs.GetValueOrDefault(region, "")
            : layout?.Zones.FirstOrDefault(z => z.Zone == zone.Id)?.Description ?? "";
        _mapShownZone = zone.Id;
        Log.Print($"[map] {stem}{(_mapArea is null ? "" : $" ({_mapArea.Name})")}");
    }

    // The area of the zone you stand in (areas.dat), or null.
    private MapArea? AreaHere(string dir)
    {
        if (_mapAreas is null)
        {
            string path = System.IO.Path.Combine(dir, "areas.dat");
            _mapAreas = System.IO.File.Exists(path) ? MapLayout.ParseAreas(System.IO.File.ReadAllText(path, System.Text.Encoding.Latin1))
                : new Dictionary<int, IReadOnlyList<MapArea>>();
        }
        Zone zone = _world.Zone;
        (float x, float y, float z) = ToRegion(_body.Position);
        return _mapAreas.TryGetValue(zone.Id, out var list) ? list.FirstOrDefault(a => a.Contains(x - zone.X, y - zone.Y, z)) : null;
    }

    // The region's name as the install has it (loading.dat, converted by `make loading`: "Albion"), else its number.
    private string RegionName(ushort region)
    {
        string csv = System.IO.Path.Combine(_libraryPath ?? "", "loading", "loading.csv");
        _regionNames ??= System.IO.File.Exists(csv) ? LoadingScreens.ReadCsv(System.IO.File.ReadAllText(csv)) : [];
        return _regionNames.TryGetValue(region, out var r) && r.Name.Length > 0 ? r.Name : $"Region {region}";
    }

    private Dictionary<int, (string Name, bool Instance, string[] Stems)>? _regionNames;

    // Each frame while open: the marks, and the picture again after a zone change.
    private void UpdateMap()
    {
        if (!_mapWindow.Visible)
            return;
        if (_mapShownZone != _world.Zone.Id || (!_mapRegion && MapsDir is string d && AreaHere(d) != _mapAreaHere))
        {
            _mapZoneChosen = false;   // a new zone or area shows its own map again
            RefreshMap();
        }
        (float x, float y, _) = ToRegion(_body.Position);
        _mapMarks.Player = MapPixel(x, y);
        // Where the arrow is, in numbers, for checking it against the picture.
        ushort heading = HeadingFromYaw(_bodyYaw);
        string pixel = _mapMarks.Player is Vector2 px ? $"   map {px.X * 256f / MapSize:0},{px.Y * 256f / MapSize:0} of 256" : "";
        _mapWhere.Text = $"x {x:0} y {y:0}   heading {heading} ({Compass(heading)}){pixel}";
        _mapMarks.Facing = _bodyYaw;
        _mapMarks.Goal = _walkPoint is Vector3 goal ? MapPixel(ToRegion(goal).Item1, ToRegion(goal).Item2) : null;
        _mapMarks.QueueRedraw();
    }

    // A region point on the shown picture (window pixels), or null when it is off this picture. A zone's picture
    // covers the part regions.dat gives (offset and size; the whole zone when it gives none).
    private Vector2? MapPixel(float x, float y)
    {
        float scale = MapSize / 256f;
        IReadOnlyList<RegionMap> maps = _regionMaps ?? [];
        if (!_mapRegion)
        {
            Zone z = _world.Zone;
            MapZone entry = _mapArea?.AsMap() ?? MapLayout.Find(maps, _world.Position.RegionId, z.Id) ?? new MapZone(z.Id, 0, 0, "");
            (float across, float down) = entry.Fraction(x - z.X, y - z.Y, z.Width, z.Height);
            return new Vector2(across, down) * MapSize;
        }
        if (Zones.Find(_world.Position.RegionId, x, y) is not Zone zone
            || maps.FirstOrDefault(m => m.Region == _world.Position.RegionId) is not RegionMap map
            || map.Zones.FirstOrDefault(mz => mz.Zone == zone.Id) is not MapZone onMap)
            return null;
        (float a, float d) = onMap.Fraction(x - zone.X, y - zone.Y, zone.Width, zone.Height);
        return new Vector2(onMap.Left + a * map.ZoneWidth, onMap.Top + d * map.ZoneHeight) * scale;
    }

    // A click on the map: the region point under it, then run there.
    private void OnMapClicked(InputEvent e)
    {
        if (e is not InputEventMouseButton { ButtonIndex: MouseButton.Left, Pressed: true } click)
            return;
        (float X, float Y)? target = null;
        IReadOnlyList<RegionMap> maps = _regionMaps ?? [];
        if (!_mapRegion)
        {
            Zone z = _world.Zone;
            MapZone entry = _mapArea?.AsMap() ?? MapLayout.Find(maps, _world.Position.RegionId, z.Id) ?? new MapZone(z.Id, 0, 0, "");
            (float lx, float ly) = entry.Local(click.Position.X / MapSize, click.Position.Y / MapSize, z.Width, z.Height);
            target = (z.X + lx, z.Y + ly);
        }
        else if (maps.FirstOrDefault(m => m.Region == _world.Position.RegionId) is RegionMap map)
        {
            Vector2 p = click.Position * (256f / MapSize);
            foreach (MapZone mz in map.Zones)
                if (p.X >= mz.Left && p.X < mz.Left + map.ZoneWidth && p.Y >= mz.Top && p.Y < mz.Top + map.ZoneHeight
                    && Zones.All.FirstOrDefault(z => z.Id == mz.Zone) is Zone zone)
                {
                    (float lx, float ly) = mz.Local((p.X - mz.Left) / map.ZoneWidth, (p.Y - mz.Top) / map.ZoneHeight, zone.Width, zone.Height);
                    target = (zone.X + lx, zone.Y + ly);
                }
        }
        _mapPicture.AcceptEvent();
        if (target is not var (tx, ty) || _dead || !_chase)
            return;
        Log.Print($"[map] run to x {tx:0} y {ty:0}");
        (_walkPoint, _walkUntil, _shotOnArrival, _walkTo) = (ToGodot(tx, ty, 0), _seconds + 600, false, 0);
    }

    // The arrow (you, pointing the way you face) and the goal's cross, drawn over the picture.
    private sealed partial class MapMarks : Control
    {
        public Vector2? Player, Goal;
        public float Facing;

        public override void _Draw()
        {
            if (Goal is Vector2 g)
            {
                var gold = new Color(1f, 0.85f, 0.25f);
                DrawLine(g + new Vector2(-6, -6), g + new Vector2(6, 6), gold, 3);
                DrawLine(g + new Vector2(-6, 6), g + new Vector2(6, -6), gold, 3);
                if (Player is Vector2 from)
                    DrawDashedLine(from, g, new Color(gold, 0.6f), 2, 6);
            }
            if (Player is not Vector2 p)
                return;
            // The body faces its -Z: Godot -Z is region -Y, up on the map; yaw turns it toward -X (left).
            Vector2 dir = new(-Mathf.Sin(Facing), -Mathf.Cos(Facing));
            Vector2 side = new(-dir.Y, dir.X);
            Vector2[] arrow = [p + dir * 11, p - dir * 7 + side * 7, p - dir * 3, p - dir * 7 - side * 7];
            DrawColoredPolygon(arrow, new Color(1f, 0.25f, 0.2f));
            DrawPolyline([.. arrow, arrow[0]], Colors.Black, 1.5f);
        }
    }
}
