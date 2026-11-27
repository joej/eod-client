// SPDX-License-Identifier: GPL-3.0-or-later
//
// Camera-facing nodes (NiBillboardNode): a model's "bb<mode>__<name>" node (GltfExporter.BillboardNode) has its meshes in the
// NIF node's own frame; each frame its rotation is built from scratch, as Gamebryo's is: +Z at the viewer, +Y up. Modes
// (Gamebryo's): 0 and 2 face the camera's plane with the camera's up; 1 stays upright (the model's up) and turns about it
// (Camelot's wall coronas); 3 and 4 face the camera's position. The node's stored rotation isn't used (inferred from the
// coronas: flat in the node's XY plane, they only show as glows this way). What uses them: lamp and torch glows (Camelot's wall coronas lay flat as discs
// before), many spell effects, far tree cards. Ours: one helper node per billboard; beyond FarMetres it isn't turned.

using Godot;

namespace EodClient;

public static class Billboards
{
    private const string GlowMeta = "eod_glow";

    /// <summary>
    /// A world model's glowing sprites (camera-facing, additive: a sconce's flame and its corona) each get a small warm light
    /// under Modern particles, as fires do (FireLight: same flicker, hidden under Classic, fading out by 55 m); sprites within
    /// a metre of one already lit share it. Ours: retail lights nothing from them. Zone objects and keeps only, not effects.
    /// </summary>
    public static void AddGlowLights(Node3D model)
    {
        var lit = new System.Collections.Generic.List<Vector3>();
        foreach (Node n in model.FindChildren("bb*", "Node3D", true, false))
        {
            if (n is not Node3D node || !node.HasMeta(GlowMeta))
                continue;
            // Relative to the model by local transforms: a template isn't in the tree yet.
            Transform3D t = Transform3D.Identity;
            for (Node? p = node; p is not null && p != model; p = p.GetParent())
                if (p is Node3D p3)
                    t = p3.Transform * t;
            Vector3 at = t.Origin;
            if (lit.Exists(p => p.DistanceTo(at) < 1f))
                continue;
            lit.Add(at);
            model.AddChild(FireLight.Glow(at));
        }
    }

    /// <summary>Gives every camera-facing node in a loaded model its turning helper.</summary>
    public static void Attach(Node3D scene)
    {
        foreach (Node n in scene.FindChildren("bb*", "Node3D", true, false))
        {
            string name = n.Name;
            if (name.Length < 5 || !char.IsAsciiDigit(name[2]) || !name[3..].StartsWith(DaocAssets.Nif.GltfExporter.DoorPartSeparator))
                continue;
            n.AddChild(new BillboardFacer { Name = "Facer", Mode = name[2] - '0' });
            foreach (Node c in n.GetChildren())
                if (c is MeshInstance3D mi && System.Linq.Enumerable.Range(0, mi.GetSurfaceOverrideMaterialCount())
                        .Any(i => ModelTexturing.IsGlow(mi.GetSurfaceOverrideMaterial(i))))
                    n.SetMeta(GlowMeta, true);
        }
    }
}

/// <summary>Turns its parent to the camera every frame (Billboards).</summary>
public partial class BillboardFacer : Node
{
    private const float FarMetres = 400f;

    [Export] public int Mode;   // exported, so a Duplicate()d model (gear) keeps it

    public override void _Process(double delta)
    {
        if (GetParent() is not Node3D node || !node.IsVisibleInTree() || GetViewport()?.GetCamera3D() is not Camera3D camera)
            return;
        Vector3 at = node.GlobalPosition, eye = camera.GlobalPosition;
        if (at.DistanceSquaredTo(eye) > FarMetres * FarMetres)
            return;
        Basis parent = node.GetParentNode3D()?.GlobalBasis ?? Basis.Identity;
        Vector3 scale = node.GlobalBasis.Scale;
        Vector3 z, y;
        if (Mode == 1)
        {
            y = parent.Y.Normalized();   // the model's up
            Vector3 toEye = eye - at;
            z = toEye - y * toEye.Dot(y);
            if (z.LengthSquared() < 1e-8f)
                return;
            z = z.Normalized();
        }
        else
        {
            z = Mode is 3 or 4 ? (eye - at).Normalized() : camera.GlobalBasis.Z.Normalized();
            y = camera.GlobalBasis.Y;
            y = (y - z * y.Dot(z));
            if (y.LengthSquared() < 1e-8f)
                return;
            y = y.Normalized();
        }
        Vector3 x = y.Cross(z);
        node.GlobalBasis = new Basis(x * scale.X, y * scale.Y, z * scale.Z);
    }
}
