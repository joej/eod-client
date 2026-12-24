// SPDX-License-Identifier: GPL-3.0-or-later
//
// WorldView: weather, as the client draws it from the server's 0x92 (daoc-re's time-of-day and weather note, RE/79;
// DaocProtocol.Session.Storm holds the rules). A storm is a band along x drifting east; inside it, the sky, lights and fog
// colour blend from the sky file's clear state to its stormy one (ApplySkyTime), the fog closes in (ApplyViewDistance),
// and past a quarter of the fade it rains or snows by the zone's temperature (sky.csv "temperature", from zones.dat).
// Drops and flakes: the sky file's [rain] and [snow] (sky.csv rain.* / snow.*), drawn by shaders/precipitation.gdshader
// round the player, round(weight × max) of them. Rain splashes: up to 150 × the rain weight, at random spots within ±512
// units, each 0.15 s, with rainsplash.tga (the note); ours: drawn as a standing card 16 units across where a ray down
// finds the ground, roofs or water, fading as it goes. Not built: the .nhd roof cover (rain still falls through roofs),
// the cloud layers' storm variants, the sun disk in a storm. No weather in a dungeon (ours).
// --weather [X WIDTH FOGDIFFUSION SPEED INTENSITY | here [INTENSITY]] fakes a 0x92 offline; "here" centres a 64000-unit
// storm on the player, at speed 1. --temperature T sets every zone's temperature (to see snow).

using DaocProtocol.Packets;
using DaocProtocol.Session;
using Godot;

namespace EodClient;

public partial class WorldView
{
    private readonly Storm _storm = new();
    private StormWeights _weather = StormWeights.None;
    private float _weatherSky;          // the sky weight ApplySkyTime and ApplyViewDistance last used
    private double _weatherAppliedAt = -1;
    private float? _temperatureOverride;
    private readonly System.Collections.Generic.Dictionary<ushort, float> _zoneTemperatures = [];
    private MeshInstance3D? _rain, _snow;
    private ShaderMaterial? _rainMaterial, _snowMaterial;
    private int _rainMax, _snowMax;
    private string? _precipitationSky;   // the sky whose [rain]/[snow] the meshes were built from
    private MultiMeshInstance3D? _splashes;
    private float[] _splashAge = [];
    private Vector3[] _splashAt = [];
    private readonly System.Random _splashRandom = new(92);

    private const int SplashMax = 150;
    private const float SplashLife = 0.15f, SplashRange = 512, SplashSize = 16;

    private void OnWeather(Weather w)
    {
        _storm.Apply(w, _seconds, _streamHere);
        Log.Print(w.Clears ? "[world] weather: clear"
            : $"[world] weather: storm front x {w.X}, width {w.Width}, fade {w.FogDiffusion}, speed {w.Speed}/s, intensity {w.Intensity}%");
    }

    // Dev: --weather and --temperature (WorldView.Shots calls this with the command line).
    private void WeatherArgs(string[] args)
    {
        int tAt = System.Array.IndexOf(args, "--temperature");
        if (tAt >= 0 && tAt + 1 < args.Length && float.TryParse(args[tAt + 1], System.Globalization.CultureInfo.InvariantCulture, out float t))
            _temperatureOverride = t;
        int at = System.Array.IndexOf(args, "--weather");
        if (at < 0 || at + 1 >= args.Length)
            return;
        if (args[at + 1] == "here")
        {
            ushort intensity = at + 2 < args.Length && ushort.TryParse(args[at + 2], out ushort i) ? i : (ushort)100;
            (float x, _, _) = ToRegion(_body.Position);
            OnWeather(new Weather((uint)Mathf.Max(0, x + 32_000), 64_000, 16_000, 1, intensity));
        }
        else if (at + 5 < args.Length && uint.TryParse(args[at + 1], out uint fx) && uint.TryParse(args[at + 2], out uint width)
            && ushort.TryParse(args[at + 3], out ushort fade) && ushort.TryParse(args[at + 4], out ushort speed)
            && ushort.TryParse(args[at + 5], out ushort strength))
            OnWeather(new Weather(fx, width, fade, speed, strength));
    }

    // The zone's temperature from its sky.csv (zones.dat's; 40 when it has none), cached per zone.
    private float ZoneTemperature(ushort zone)
    {
        if (_temperatureOverride is float forced)
            return forced;
        if (_zoneTemperatures.TryGetValue(zone, out float t))
            return t;
        t = Storm.DefaultTemperature;
        if (ConvertedZoneDir(zone) is string dir && Godot.FileAccess.FileExists(dir.PathJoin("sky.csv")))
            foreach (string line in TextFiles.Read(dir.PathJoin("sky.csv")).Split('\n'))
                if (line.StartsWith("temperature,") && float.TryParse(line["temperature,".Length..].Trim(),
                        System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float v))
                    t = v;
        return _zoneTemperatures[zone] = t;
    }

    private void UpdateWeather(double delta)
    {
        (float x, _, _) = ToRegion(_body.Position);
        _weather = _inDungeon ? StormWeights.None : _storm.Advance(_seconds, x, ZoneTemperature(_streamHere), (float)delta);
        // Sky, lights and fog follow the sky weight; re-applied when it has moved by a hundredth, at most four times a second.
        if (Mathf.Abs(_weather.Sky - _weatherSky) >= 0.01f || _weather.Sky == 0 && _weatherSky > 0)
        {
            if (_seconds - _weatherAppliedAt >= 0.25 || _weather.Sky == 0)
            {
                (_weatherSky, _weatherAppliedAt) = (_weather.Sky, _seconds);
                ApplySkyTime();
                ApplyViewDistance(_viewSetting, quiet: true);
            }
        }
        UpdatePrecipitation((float)delta);
    }

    private void UpdatePrecipitation(float dt)
    {
        if (_weather.Rain <= 0 && _weather.Snow <= 0 && _rain is null && _snow is null)
            return;
        string sky = _skyValues?.GetValueOrDefault("sky") ?? "";
        if (sky != _precipitationSky)
            BuildPrecipitation(sky);
        Vector3 feet = _body.GlobalPosition;
        if (_rainMaterial is not null && _rain is not null)
        {
            int n = Mathf.RoundToInt(_weather.Rain * _rainMax);
            _rain.Visible = n > 0;
            _rainMaterial.SetShaderParameter("centre", feet);
            _rainMaterial.SetShaderParameter("drawn", (float)Mathf.RoundToInt(n * 4 / Mathf.Pi));   // the square holds the ring
        }
        if (_snowMaterial is not null && _snow is not null)
        {
            int n = Mathf.RoundToInt(_weather.Snow * _snowMax);
            _snow.Visible = n > 0;
            _snowMaterial.SetShaderParameter("centre", feet);
            _snowMaterial.SetShaderParameter("drawn", (float)Mathf.RoundToInt(n * 4 / Mathf.Pi));
        }
        UpdateSplashes(dt, feet);
    }

    // The drop and flake meshes for this sky's [rain] and [snow]; a sky without them draws none.
    private void BuildPrecipitation(string sky)
    {
        _precipitationSky = sky;
        foreach (Node? n in new Node?[] { _rain, _snow, _splashes })
            n?.QueueFree();
        (_rain, _snow, _splashes, _rainMaterial, _snowMaterial, _rainMax, _snowMax) = (null, null, null, null, null, 0, 0);
        float U(string key, float fallback) => SkyNumber(key, fallback) * RegionMetresPerUnit;
        Color Rgba(string key, Color fallback) => _skyValues?.TryGetValue(key, out string? v) == true && Floats(v) is { Length: >= 3 } f
            ? new Color(f[0] / 255f, f[1] / 255f, f[2] / 255f, f.Length > 3 ? f[3] / 255f : 1f) : fallback;
        var shader = GD.Load<Shader>("res://shaders/precipitation.gdshader");

        _rainMax = (int)SkyNumber("rain.max_drops", 0);
        if (_rainMax > 0)
        {
            _rainMaterial = new ShaderMaterial { Shader = shader };
            _rainMaterial.SetShaderParameter("inner", U("rain.inner_radius", 40));
            _rainMaterial.SetShaderParameter("outer", U("rain.outer_radius", 800));
            _rainMaterial.SetShaderParameter("ceiling", U("rain.ceiling", 400));
            _rainMaterial.SetShaderParameter("floor_h", U("rain.floor", -200));
            _rainMaterial.SetShaderParameter("speed", U("rain.velocity", 500));
            _rainMaterial.SetShaderParameter("drop_length", U("rain.drop_length", 20));
            _rainMaterial.SetShaderParameter("top_color", Rgba("rain.top_color", new Color(0.63f, 0.63f, 0.63f, 0f)));
            _rainMaterial.SetShaderParameter("bot_color", Rgba("rain.bot_color", new Color(0.63f, 0.63f, 0.63f, 0.25f)));
            _rain = PrecipitationMesh("Rain", Mathf.CeilToInt(_rainMax * 4 / Mathf.Pi), _rainMaterial);
            BuildSplashes();
        }
        _snowMax = (int)SkyNumber("snow.max_flakes", 0);
        if (_snowMax > 0)
        {
            _snowMaterial = new ShaderMaterial { Shader = shader };
            _snowMaterial.SetShaderParameter("flakes", true);
            _snowMaterial.SetShaderParameter("inner", U("snow.inner_radius", 40));
            _snowMaterial.SetShaderParameter("outer", U("snow.outer_radius", 300));
            _snowMaterial.SetShaderParameter("ceiling", U("snow.ceiling", 400));
            _snowMaterial.SetShaderParameter("floor_h", U("snow.floor", -200));
            _snowMaterial.SetShaderParameter("speed", U("snow.velocity", 25));
            _snowMaterial.SetShaderParameter("flake_radius", U("snow.flake_radius", 0.5f));
            _snowMaterial.SetShaderParameter("flake_color", Rgba("snow.flake_color", Colors.White));
            _snowMaterial.SetShaderParameter("drift_chance", SkyNumber("snow.drift_chance", 0) / 100f);
            _snowMaterial.SetShaderParameter("drift_amount", U("snow.drift_amount", 0));
            _snowMaterial.SetShaderParameter("drift_period", Mathf.Max(0.1f, SkyNumber("snow.drift_period", 5)));
            string flake = System.IO.Path.GetFileNameWithoutExtension(_skyValues?.GetValueOrDefault("snow.flake_texture") ?? "snowflake");
            if (ModelTexturing.Load(flake, PrecipitationTextureDirs()) is { } tex)
                _snowMaterial.SetShaderParameter("flake_texture", tex);
            _snow = PrecipitationMesh("Snow", Mathf.CeilToInt(_snowMax * 4 / Mathf.Pi), _snowMaterial);
        }
        Log.Print($"[world] weather: sky_{sky} rain {_rainMax} drops, snow {_snowMax} flakes");
    }

    private string[] PrecipitationTextureDirs()
    {
        string lib = _libraryPath ?? "";
        return [lib.PathJoin("overrides"), lib.PathJoin("textures"), lib];
    }

    // count quads at the origin: corners in UV, the drop's index in UV2.x (the shader places them). Never culled.
    private MeshInstance3D PrecipitationMesh(string name, int count, ShaderMaterial material)
    {
        var uv = new Vector2[count * 4];
        var uv2 = new Vector2[count * 4];
        var verts = new Vector3[count * 4];
        var index = new int[count * 6];
        Vector2[] corners = [new(0, 0), new(1, 0), new(1, 1), new(0, 1)];
        for (int i = 0; i < count; i++)
        {
            for (int c = 0; c < 4; c++)
                (uv[i * 4 + c], uv2[i * 4 + c]) = (corners[c], new Vector2(i, 0));
            int[] tri = [0, 1, 2, 0, 2, 3];
            for (int k = 0; k < 6; k++)
                index[i * 6 + k] = i * 4 + tri[k];
        }
        var arrays = new Godot.Collections.Array();
        arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex] = verts;
        arrays[(int)Mesh.ArrayType.TexUV] = uv;
        arrays[(int)Mesh.ArrayType.TexUV2] = uv2;
        arrays[(int)Mesh.ArrayType.Index] = index;
        var mesh = new ArrayMesh();
        mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
        mesh.CustomAabb = new Aabb(new Vector3(-1e6f, -1e6f, -1e6f), new Vector3(2e6f, 2e6f, 2e6f));
        var mi = new MeshInstance3D
        {
            Name = name, Mesh = mesh, MaterialOverride = material, Visible = false,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
        };
        AddChild(mi);
        return mi;
    }

    private void BuildSplashes()
    {
        var material = new StandardMaterial3D
        {
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
            BillboardMode = BaseMaterial3D.BillboardModeEnum.FixedY,
            VertexColorUseAsAlbedo = true,
            CullMode = BaseMaterial3D.CullModeEnum.Disabled,
            AlbedoTexture = ModelTexturing.Load("rainsplash", PrecipitationTextureDirs()),
        };
        float size = SplashSize * RegionMetresPerUnit;
        // The card stands on its foot: the quad's centre is half its height up.
        var quad = new QuadMesh { Size = new Vector2(size, size), CenterOffset = new Vector3(0, size / 2, 0), Material = material };
        var mm = new MultiMesh
        {
            TransformFormat = MultiMesh.TransformFormatEnum.Transform3D, UseColors = true, Mesh = quad, InstanceCount = SplashMax,
            VisibleInstanceCount = 0,
        };
        _splashes = new MultiMeshInstance3D { Name = "RainSplashes", Multimesh = mm, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off };
        _splashAge = new float[SplashMax];
        _splashAt = new Vector3[SplashMax];
        for (int i = 0; i < SplashMax; i++)
            _splashAge[i] = (float)_splashRandom.NextDouble() * SplashLife;
        AddChild(_splashes);
    }

    private void UpdateSplashes(float dt, Vector3 feet)
    {
        if (_splashes?.Multimesh is not { } mm)
            return;
        int n = Mathf.RoundToInt(_weather.Rain * SplashMax);
        mm.VisibleInstanceCount = n;
        if (n == 0)
            return;
        float range = SplashRange * RegionMetresPerUnit;
        var space = GetWorld3D().DirectSpaceState;
        for (int i = 0; i < n; i++)
        {
            _splashAge[i] += dt;
            if (_splashAge[i] >= SplashLife)
            {
                _splashAge[i] %= SplashLife;
                float x = feet.X + ((float)_splashRandom.NextDouble() * 2 - 1) * range;
                float z = feet.Z + ((float)_splashRandom.NextDouble() * 2 - 1) * range;
                // Down from the drops' ceiling to well below the feet: the first ground, roof, object or water hit.
                var ray = PhysicsRayQueryParameters3D.Create(new Vector3(x, feet.Y + 400 * RegionMetresPerUnit, z),
                    new Vector3(x, feet.Y - 1000 * RegionMetresPerUnit, z), ~(EntityLayer | WallLayer | ClimbLayer | MarkerLayer));
                var hit = space.IntersectRay(ray);
                _splashAt[i] = hit.Count > 0 ? hit["position"].AsVector3() : new Vector3(x, -1e5f, z);
            }
            mm.SetInstanceTransform(i, new Transform3D(Basis.Identity, _splashAt[i]));
            mm.SetInstanceColor(i, new Color(1, 1, 1, 1 - _splashAge[i] / SplashLife));
        }
    }
}
