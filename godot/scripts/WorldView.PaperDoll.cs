// SPDX-License-Identifier: GPL-3.0-or-later
//
// WorldView: the paper doll, the figure in the Inventory page's frame. Retail draws the character there standing, facing
// the viewer, full height in the arch, with "Enc: <carried>/<max>" along the frame's foot (owner's retail screenshot,
// 2026-12-24; daoc-re RE/81: a view object at (40, 36), the figure area 57-135 x 68-230). Ours: a copy of our own
// figure, dressed by the same code as the one in the world (Outfit), in a small 3-D view of its own; redressed whenever
// our gear changes. Idle clip, even light and the framing are ours.

using System.Linq;
using Godot;

namespace EodClient;

public partial class WorldView
{
    private SubViewport? _dollView;
    private Node3D? _dollFigure;
    private Camera3D? _dollCamera;
    private bool _dollDirty = true;

    // The view inside the figure frame (`frame`, page pixels × s); it ignores the mouse, so drops still reach the frame.
    private void BuildPaperDoll(Control frame)
    {
        _dollView = new SubViewport
        {
            OwnWorld3D = true, TransparentBg = true, Msaa3D = Viewport.Msaa.Msaa4X,
            RenderTargetUpdateMode = SubViewport.UpdateMode.WhenParentVisible,
        };
        var container = new SubViewportContainer
        {
            Stretch = true, Size = frame.Size, MouseFilter = Control.MouseFilterEnum.Ignore,
        };
        container.AddChild(_dollView);
        frame.AddChild(container);
        _dollView.AddChild(new WorldEnvironment
        {
            Environment = new Godot.Environment
            {
                BackgroundMode = Godot.Environment.BGMode.ClearColor,
                AmbientLightSource = Godot.Environment.AmbientSource.Color,
                AmbientLightColor = new Color(0.55f, 0.55f, 0.55f),
            },
        });
        _dollView.AddChild(new DirectionalLight3D { RotationDegrees = new Vector3(-30, 20, 0), LightEnergy = 0.9f });
        _dollCamera = new Camera3D { Fov = 30, Near = 0.05f, Current = true };
        _dollView.AddChild(_dollCamera);
        _dollFigure = null;
        _dollDirty = true;
    }

    // Called with the page's refresh: (re)build the figure when our gear changed since it was last drawn.
    private void UpdatePaperDoll()
    {
        if (!_dollDirty || _dollView is null || !IsInstanceValid(_dollView) || PlayerModel == 0)
            return;
        if ((Figure(PlayerModel, catacombs: true) ?? Figure(PlayerModel)) is not { } figure)
            return;
        _dollDirty = false;
        _dollFigure?.QueueFree();
        var inst = (Node3D)figure.Template.Duplicate();
        inst.Scale = new Vector3(figure.Scale, figure.Scale, figure.Scale);
        Outfit(inst, PlayerModel, PlayerLook, PlayerWorn, PlayerHoodUp, false, _ownHelmHidden, PlayerActiveWeapons, false);
        _dollView.AddChild(inst);   // figures face +Z: towards a camera on +Z
        _dollFigure = inst;
        if (inst.FindChildren("*", "AnimationPlayer", true, false).FirstOrDefault() is AnimationPlayer anim && anim.HasAnimation("idle"))
            anim.Play("idle");
        FrameDoll(inst);
    }

    // The whole figure in the frame, a little headroom above and room for the Enc line below (ours).
    private void FrameDoll(Node3D figure)
    {
        Aabb? box = null;
        foreach (MeshInstance3D mi in figure.FindChildren("*", "MeshInstance3D", true, false).OfType<MeshInstance3D>())
        {
            if (!mi.Visible)
                continue;
            Aabb b = mi.GlobalTransform * mi.GetAabb();
            box = box is Aabb a ? a.Merge(b) : b;
        }
        if (box is not Aabb all || _dollCamera is null || _dollView is null)
            return;
        float height = all.Size.Y * 1.18f;
        float aspect = _dollView.Size.Y > 0 ? (float)_dollView.Size.X / _dollView.Size.Y : 0.6f;
        float half = Mathf.DegToRad(_dollCamera.Fov / 2);
        float fit = Mathf.Max(height / 2, all.Size.X * 1.1f / 2 / aspect);
        float distance = fit / Mathf.Tan(half);
        Vector3 centre = all.GetCenter() - new Vector3(0, all.Size.Y * 0.06f, 0);
        _dollCamera.Position = centre + new Vector3(0, 0, distance + all.Size.Z / 2);
        _dollCamera.LookAt(centre, Vector3.Up);
    }
}
