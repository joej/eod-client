// SPDX-License-Identifier: GPL-3.0-or-later

using System.Numerics;
using System.Text.Json;
using DaocAssets.Nif;

namespace DaocAssets.Tests;

/// <summary>Particle systems in a model: read from both NIF versions and written for the client in its frame.</summary>
public sealed class NifParticlesTests
{
    private static byte[] Controller(int modifier)
    {
        var w = new List<byte>();
        void I(int v) => w.AddRange(BitConverter.GetBytes(v));
        void F(float v) => w.AddRange(BitConverter.GetBytes(v));
        void S(ushort v) => w.AddRange(BitConverter.GetBytes(v));
        I(-1); S(8); F(1); F(0); F(0); F(3); I(-1);          // NiTimeController: next, flags, freq, phase, start, stop, target
        F(52.5f); F(5.25f); F(0.1f); F(0.2f); F(0.3f); F(0.4f);   // speed, random, declination (+var), planar (+var)
        F(0); F(0); F(1); F(1); F(1); F(1); F(1);             // normal, colour
        F(10); F(0.03f); F(3.03f); w.Add(0);                  // size, emit start, stop, reset byte
        F(30); F(0.4f); F(0.33f); S(1);                       // rate, lifetime, random, emit flags
        F(16); F(16); F(0); I(5);                             // start random box, emitter
        S(0); F(0); I(0); I(0); S(0);                         // unknowns
        S(2); S(2); w.AddRange(new byte[80]);                 // two particles as saved
        I(-1); I(modifier); I(-1); w.Add(0);                  // link, first modifier, link 2, trailer
        return [.. w];
    }

    [Fact]
    public void TheControllerIsReadToItsEnd()
    {
        byte[] bytes = Controller(7);
        var c = new NifCursor(bytes);
        var ctl = Assert.IsType<NifParticleReader.Controller>(NifParticleReader.Read(ref c, "NiParticleSystemController"));
        Assert.Equal(bytes.Length, c.Pos);
        Assert.Equal((52.5f, 10f, 30f, 0.4f, 5, 7, 2), (ctl.Speed, ctl.Size, ctl.EmitRate, ctl.Lifetime, ctl.Emitter, ctl.Modifier, ctl.Particles));
        Assert.Equal((0.1f, 0.2f, 0.3f, 0.4f), (ctl.Declination, ctl.DeclinationVariation, ctl.PlanarAngle, ctl.PlanarAngleVariation));
        Assert.Equal(new Vector3(16, 16, 0), ctl.StartRandom);
    }

    [Fact]
    public void ColourKeysSkipTheirTangents()
    {
        var w = new List<byte>();
        void U(uint v) => w.AddRange(BitConverter.GetBytes(v));
        void F(float v) => w.AddRange(BitConverter.GetBytes(v));
        U(2); U(2);                                            // two quadratic keys
        foreach (float t in new[] { 0f, 1f })
        {
            F(t); F(1); F(0.5f); F(0); F(t == 0 ? 1 : 0);      // time, RGBA
            for (int k = 0; k < 8; k++) F(9);                  // forward and backward tangents
        }
        var c = new NifCursor([.. w]);
        var data = Assert.IsType<NifParticleReader.ColorData>(NifParticleReader.Read(ref c, "NiColorData"));
        Assert.Equal(w.Count, c.Pos);
        Assert.Equal(new Vector4(1, 0.5f, 0, 0), data.Keys[1].Color);
    }

    [Fact]
    public void TheClientGetsMetresAndYUp()
    {
        // An emitter 40 units up (NIF z) sending particles up at 40 units/s, pulled down by gravity.
        var s = new NifParticleSystem
        {
            Name = "fire", Emitter = Matrix4x4.CreateTranslation(0, 0, 40), Texture = "dimflame.dds", Size = 10, Speed = 40,
            StartRandom = new Vector3(16, 8, 0), Modifiers = [new NifParticleGravity(0, 40, false, Vector3.Zero, new Vector3(0, 0, -1))],
        };
        JsonElement j = JsonDocument.Parse(NifParticleJson.ToJson([s])).RootElement.GetProperty("systems")[0];
        float[] e = j.GetProperty("emitter").EnumerateArray().Select(x => x.GetSingle()).ToArray();
        Assert.Equal(1f, e[10], 4);                            // origin y: 40 units = 1 m, up
        Assert.Equal(new[] { 1f, 0, 0, 0, 1, 0, 0, 0, 1 }, e[..9].Select(x => MathF.Round(x, 4) + 0f).ToArray());   // no turn
        Assert.Equal((1f, 0.25f), (j.GetProperty("speed").GetSingle(), j.GetProperty("size").GetSingle()));
        float[] box = j.GetProperty("box").EnumerateArray().Select(x => x.GetSingle()).ToArray();
        Assert.Equal(new[] { 0.4f, 0, 0.2f }, box.Select(x => MathF.Round(x, 4)).ToArray());   // NIF x, y -> x, z; flat in y
        JsonElement g = j.GetProperty("modifiers")[0];
        Assert.Equal(-1f, g.GetProperty("direction")[1].GetSingle(), 4);
        Assert.Equal(1f, g.GetProperty("force").GetSingle(), 4);
    }

    [Fact]
    public void CollidersReadToTheirBlocksEnd()
    {
        // twnksphere_hit's deflector as stored: next -1, controller 16, bounce 0.7, no spawn, no die, radius 50, its centre
        // 72.25 units below the particle shape; then a 1200 x 1200 floor facing up (dark_spire_crystal_02).
        var w = new List<byte>();
        void I(int v) => w.AddRange(BitConverter.GetBytes(v));
        void F(float v) => w.AddRange(BitConverter.GetBytes(v));
        I(-1); I(16); F(0.7f); w.Add(0); w.Add(0); F(50); F(0); F(0); F(-72.25f);
        var c = new NifCursor([.. w]);
        var sphere = Assert.IsType<NifParticleCollider>(Assert.IsType<NifParticleReader.Modifier>(NifParticleReader.Read(ref c, "NiSphericalCollider")).Value);
        Assert.Equal(w.Count, c.Pos);
        Assert.Equal((0.7f, false, false, 50f, -72.25f, false), (sphere.Bounce, sphere.Spawn, sphere.Die, sphere.Radius, sphere.Position.Z, sphere.Planar));

        w.Clear();
        I(-1); I(3); F(0.5f); w.Add(0); w.Add(1); F(1200); F(1200); F(0); F(0); F(-195.6f);
        F(1); F(0); F(0); F(0); F(1); F(0); F(0); F(0); F(1); F(-195.6f);
        c = new NifCursor([.. w]);
        var plane = Assert.IsType<NifParticleCollider>(Assert.IsType<NifParticleReader.Modifier>(NifParticleReader.Read(ref c, "NiPlanarCollider")).Value);
        Assert.Equal(w.Count, c.Pos);
        Assert.True(plane.Planar && plane.Die);
        Assert.Equal((1200f, 1200f, new Vector3(0, 0, 1)), (plane.Width, plane.Height, plane.Normal));
    }

    [Fact]
    public void ASphereColliderIsPlacedLikeTheForces()
    {
        // The deflector 72 units below a shape 112 units up: 40 units (1 m) up in the model, NIF z = glTF y; radius in metres.
        Matrix4x4 shape = Matrix4x4.CreateTranslation(0, 0, 112);
        var s = new NifParticleSystem
        {
            Name = "spell", Emitter = shape, Shape = shape, Texture = "gldspike.tga",
            Modifiers = [new NifParticleCollider(0.7f, false, false, new Vector3(0, 0, -72), 50)],
        };
        JsonElement c = JsonDocument.Parse(NifParticleJson.ToJson([s])).RootElement.GetProperty("systems")[0].GetProperty("modifiers")[0];
        Assert.Equal("sphere", c.GetProperty("type").GetString());
        Assert.Equal(1f, c.GetProperty("position")[1].GetSingle(), 4);
        Assert.Equal(1.25f, c.GetProperty("radius").GetSingle(), 4);
        Assert.Equal(0.7f, c.GetProperty("bounce").GetSingle(), 4);
    }

    [Fact]
    public void ARidingSystemAndATrailNameTheirNodesApart()
    {
        // A system whose shape rides on node 0 and whose emitter alone moves with node 1 (an orbiting spark leaving a
        // trail); and one that only rides.
        var trail = new NifParticleSystem { Name = "sparks", Emitter = Matrix4x4.Identity, Texture = "spark.dds", Mover = 0, EmitterMover = 1 };
        var ride = new NifParticleSystem { Name = "glow", Emitter = Matrix4x4.Identity, Texture = "glow.dds", Mover = 1 };
        JsonElement j = JsonDocument.Parse(NifParticleJson.ToJson([trail, ride], ["all__ring", "all__spark"])).RootElement.GetProperty("systems");
        Assert.Equal(("all__ring", "all__spark"), (j[0].GetProperty("mover").GetString(), j[0].GetProperty("emitter_mover").GetString()));
        Assert.Equal(JsonValueKind.Null, j[1].GetProperty("emitter_mover").ValueKind);
        Assert.Equal("all__spark", j[1].GetProperty("mover").GetString());
    }

    [Fact]
    public void ForcePointsAreStoredInTheParticleShapesFrame()
    {
        // A torch flame whose particle shape sits 400 units along x, turned a quarter about z: its gravity point 20 units
        // above the shape and a bomb pushing along the shape's x (Caer Sidi's hall sconces). In the model they are at the
        // torch and pushing along the model's y, not at the model's origin.
        Matrix4x4 shape = Matrix4x4.CreateRotationZ(MathF.PI / 2) * Matrix4x4.CreateTranslation(400, 0, 0);
        var s = new NifParticleSystem
        {
            Name = "torch", Emitter = shape, Shape = shape, Texture = "flame000.dds",
            Modifiers =
            [
                new NifParticleGravity(0, 40, true, new Vector3(0, 0, 20), new Vector3(0, 0, -1)),
                new NifParticleBomb(0, 1, 90, 0.2f, 0, 2, new Vector3(8, 0, 0), new Vector3(1, 0, 0)),
            ],
        };
        JsonElement mods = JsonDocument.Parse(NifParticleJson.ToJson([s])).RootElement.GetProperty("systems")[0].GetProperty("modifiers");
        float[] At(int i, string key) => mods[i].GetProperty(key).EnumerateArray().Select(x => MathF.Round(x.GetSingle(), 3) + 0f).ToArray();
        Assert.Equal(new[] { 10f, 0.5f, 0 }, At(0, "position"));   // 400 units = 10 m along x, 20 units = 0.5 m up
        Assert.Equal(new[] { 10f, 0, -0.2f }, At(1, "position"));  // the shape's x is the model's y (glTF -z)
        Assert.Equal(new[] { 0f, 0, -1 }, At(1, "direction"));
        Assert.Equal(new[] { 0f, -1, 0 }, At(0, "direction"));     // down stays down
    }

    [LiveFact("live-nif/campfire_sfx.nif")]
    public void ACampfireHasFlamesSmokeAndEmbers()
    {
        NifModel model = NifFile.Read(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "live-nif", "campfire_sfx.nif")));
        Assert.Equal(new[] { "dimflame.dds", "grysmoke.dds", "hotglow.dds" }, model.Particles.Select(p => p.Texture).ToArray());
        NifParticleSystem flames = model.Particles[0];
        Assert.Equal((30f, 0.4f, 30), (flames.EmitRate, flames.Lifetime, flames.MaxParticles));
        Assert.Contains(flames.Modifiers, m => m is NifParticleColors { Keys.Length: > 1 });
        Assert.Contains(flames.Modifiers, m => m is NifParticleGrowFade);
    }

    [LiveFact("live-nif/vfx_air-1010.nif")]
    public void AModelOfParticlesOnlyIsNotRefused()
    {
        // 10.1, no geometry at all: it used to be refused as "no geometry" and its effect drew nothing.
        NifModel model = NifFile.Read(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "live-nif", "vfx_air-1010.nif")));
        Assert.Empty(model.Meshes);
        Assert.Equal(2, model.Particles.Count);
        Assert.All(model.Particles, p => Assert.True(p.EmitRate > 0 && p.Lifetime > 0 && p.Texture is not null));
    }

    [Fact]
    public void VisibilityKeysAreReadWithTheirController()
    {
        var w = new List<byte>();
        void I(int v) => w.AddRange(BitConverter.GetBytes(v));
        void F(float v) => w.AddRange(BitConverter.GetBytes(v));
        I(-1); w.AddRange(BitConverter.GetBytes((ushort)12)); F(1); F(0); F(0); F(1); I(-1); I(4);   // clamped, data block 4
        var c = new NifCursor([.. w]);
        var vc = Assert.IsType<NifParticleReader.VisController>(NifParticleReader.Read(ref c, "NiVisController"));
        Assert.Equal((4, (ushort)12, 1f), (vc.Data, vc.Flags, vc.StopTime));

        var d = new List<byte>(BitConverter.GetBytes(2u));
        foreach ((float t, byte v) in new[] { (0f, (byte)0), (0.1f, (byte)1) })
        {
            d.AddRange(BitConverter.GetBytes(t));
            d.Add(v);
        }
        var dc = new NifCursor([.. d]);
        var data = Assert.IsType<NifParticleReader.VisData>(NifParticleReader.Read(ref dc, "NiVisData"));
        Assert.Equal(d.Count, dc.Pos);
        Assert.Equal(new[] { (0f, false), (0.1f, true) }, data.Keys);
    }

    [LiveFact("live-nif/arrow_cold01_strike.nif")]
    public void AnEffectsLaterBurstIsShownPartwayIn()
    {
        // The burst is a hidden shape a visibility controller shows from 0.1 s to 0.63 s, played once. It used to be
        // dropped as hidden.
        NifModel model = NifFile.Read(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "live-nif", "arrow_cold01_strike.nif")));
        NifParticleSystem burst = Assert.Single(model.Particles, p => p.Texture == "gryboom01a.dds");
        NifVisibility vis = Assert.IsType<NifVisibility>(burst.Visibility);
        Assert.False(vis.Keys.First().Visible);
        Assert.Equal(0.1f, vis.Keys.First(k => k.Visible).Time, 3);
        Assert.Equal(2, (vis.Flags >> 1) & 3);   // clamp: once
    }

    [LiveFact("live-nif/redscint_hit.nif")]
    public void MeshParticlesCarryTheirCard()
    {
        NifModel model = NifFile.Read(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "live-nif", "redscint_hit.nif")));
        NifParticleMeshes meshes = model.Particles.SelectMany(p => p.Modifiers).OfType<NifParticleMeshes>().Single();
        Assert.True(meshes.Width > 0 && meshes.Height > 0);
        Assert.True(meshes.Width >= meshes.Height);
    }
}
