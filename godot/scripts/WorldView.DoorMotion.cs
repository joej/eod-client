// SPDX-License-Identifier: GPL-3.0-or-later
//
// WorldView: Modern keep doors (Settings → Graphics, off by default), ours, not retail. A door without keyframes (some keep
// pieces: mainkeep_lvl*, bridges, outposts, posterns) shows nothing when it opens in retail as far as is known, and outdoors
// it keeps blocking. With Modern doors on, an opening one swings 90° about a guessed hinge, or fades when no hinge can be
// found, and lets the player through until it has closed again, so "open" looks open and is walkable.
// The hinge: the door's visible meshes as a box in the model's frame; it must be a slab (width at least twice its
// thickness). Of the two vertical edges at the ends of its width, the hinge is the one away from a modelled handle (a ring or
// knob standing out of the leaf; a wall test alone can pick the handle end). Without one (a plain box, the handle only
// painted), the one with a wall right beyond it (both: the first). It swings to the side with room for the leaf; with room on both,
// away from the character. No handle and no wall at either end, or no room on either side: it fades instead.

using Godot;

namespace EodClient;

public partial class WorldView
{
    private const float StillDoorSeconds = 1f;   // a simple door's default open time (15 frames at 15 per second; daoc-re)
    private const float StillDoorFade = 0.7f;      // how transparent a faded door gets (ours)

    // Each moved still door's part and its rest transform, so a close puts it back exactly.
    private readonly System.Collections.Generic.Dictionary<uint, (Node3D Part, Transform3D Home)> _stillDoorRest = new();
    private readonly System.Collections.Generic.Dictionary<uint, Tween> _stillDoorTweens = new();

    /// <summary>Set by --modern-doors: as the setting, without saving it.</summary>
    private bool _forceModernDoors;

    private bool ModernDoors => _forceModernDoors || ClientSettings.ModernDoors;

    // A still door opens or closes (OnDoorChanged): with Modern doors, swing or fade it, and its collision follows.
    private void MoveStillDoor(uint id, Node3D model, string door, bool open)
    {
        if (!ModernDoors && !_stillDoorRest.ContainsKey(id))
            return;   // Classic: nothing moves (a door moved before the setting went off still closes back)
        Node3D? part = null;
        foreach (Node3D p in DoorParts(model, door))
        {
            part = p;
            break;
        }
        if (part is null)
            return;
        if (_stillDoorTweens.Remove(id, out Tween? running))
            running.Kill();
        if (!_stillDoorRest.TryGetValue(id, out var rest))
            _stillDoorRest[id] = rest = (part, part.Transform);

        if (open)
        {
            SetDoorBlocking(model, door, false);
            if (StillDoorHinge(model, part) is var (pivot, angle))
            {
                Log.Print($"[world] door {id}: modern swing {Mathf.RadToDeg(angle):0}°");
                Tween(id, t => part.Transform = Swung(rest.Home, part, pivot, angle * t));
            }
            else
            {
                Log.Print($"[world] door {id}: modern fade (no hinge found)");
                Fallbacks.Note("door fades (no hinge)", $"{id}");
                Tween(id, t => SetDoorFade(part, StillDoorFade * t));
            }
            return;
        }
        // Closing: back to rest (whichever way it went), then it blocks again.
        Transform3D from = part.Transform;
        float fadeFrom = DoorFade(part);
        Tween(id, t =>
        {
            part.Transform = from.InterpolateWith(rest.Home, t);
            SetDoorFade(part, fadeFrom * (1 - t));
        }, () =>
        {
            part.Transform = rest.Home;
            _stillDoorRest.Remove(id);
            SetDoorBlocking(model, door, true);
        });
    }

    private void Tween(uint id, System.Action<float> step, System.Action? done = null)
    {
        Tween tween = CreateTween();
        tween.TweenMethod(Callable.From<float>(t => step(t)), 0f, 1f, StillDoorSeconds);
        tween.Finished += () =>
        {
            _stillDoorTweens.Remove(id);
            done?.Invoke();
        };
        _stillDoorTweens[id] = tween;
    }

    // The part's rest transform turned by angle about a vertical line through pivot (world), in the part's parent's frame.
    private static Transform3D Swung(Transform3D rest, Node3D part, Vector3 pivotWorld, float angle)
    {
        Transform3D toParent = part.GetParentNode3D()?.GlobalTransform.AffineInverse() ?? Transform3D.Identity;
        Vector3 pivot = toParent * pivotWorld;
        Vector3 up = (toParent.Basis * Vector3.Up).Normalized();
        var turn = new Transform3D(new Basis(up, angle), Vector3.Zero);
        return new Transform3D(Basis.Identity, pivot) * turn * new Transform3D(Basis.Identity, -pivot) * rest;
    }

    // The hinge (a point on it, world) and the signed swing angle, or null when the door should fade.
    private (Vector3 Pivot, float Angle)? StillDoorHinge(Node3D model, Node3D part)
    {
        // The visible meshes' box in the model's frame (the door stands upright in it; the model may be turned).
        Transform3D toModel = model.GlobalTransform.AffineInverse();
        Aabb? box = null;
        var bodies = new Godot.Collections.Array<Rid>();
        foreach (Node n in Descendants(part))
        {
            if (n is CollisionObject3D body)
                bodies.Add(body.GetRid());
            if (n is MeshInstance3D mi && mi.IsVisibleInTree() && !mi.Name.ToString().StartsWith("eod", System.StringComparison.Ordinal))
            {
                Aabb b = (toModel * mi.GlobalTransform) * mi.GetAabb();
                box = box is Aabb a ? a.Merge(b) : b;
            }
        }
        if (box is not Aabb door)
            return null;
        Vector3 size = door.Size;
        bool alongX = size.X >= size.Z;
        float width = alongX ? size.X : size.Z, thick = alongX ? size.Z : size.X;
        if (width < 2 * thick || width < 0.3f || size.Y < 0.5f)
            return null;   // not a door-like slab

        Transform3D toWorld = model.GlobalTransform;
        Vector3 centre = door.GetCenter();
        Vector3 axis = alongX ? Vector3.Right : Vector3.Back;     // along the width, model frame
        Vector3 across = alongX ? Vector3.Back : Vector3.Right;   // the door's normal, model frame
        PhysicsDirectSpaceState3D space = GetWorld3D().DirectSpaceState;
        bool Hits(Vector3 fromModel, Vector3 dirModel, float length)
        {
            Vector3 a = toWorld * fromModel, b = toWorld * (fromModel + dirModel * length);
            var q = PhysicsRayQueryParameters3D.Create(a, b);
            q.CollisionMask = ~NotSolid | WallLayer;
            q.Exclude = bodies;
            q.HitBackFaces = true;
            return space.IntersectRay(q).Count > 0;
        }
        // A wall right beyond each end, at half height: up to a fifth of the width (and at least 0.2 m) out.
        float reach = Mathf.Max(0.2f, width * 0.2f);
        Vector3 endA = centre - axis * (width / 2 - 0.02f), endB = centre + axis * (width / 2 - 0.02f);
        bool wallA = Hits(endA, -axis, reach), wallB = Hits(endB, axis, reach);
        // A modelled handle decides; without one, the end with a wall beyond it (both: the first).
        int? handle = HandleEnd(part, toModel, centre, axis, across, width, size.Y);
        if (handle is null && !wallA && !wallB)
            return null;
        bool hingeA = handle is int h ? h > 0 : wallA;   // the handle at the +axis end: the hinge is at the −axis end
        if (handle is not null)
            Log.Print("[world] door: hinge on the edge away from its handle");
        Vector3 hinge = hingeA ? endA - axis * 0.02f : endB + axis * 0.02f;
        Vector3 toFree = hingeA ? axis : -axis;   // from the hinge along the leaf
        // Room for the leaf on each side: a ray from the hinge across, and one from the leaf's middle, the leaf's length out.
        Vector3 mid = hinge + toFree * (width / 2);
        bool roomPlus = !Hits(hinge + toFree * 0.1f, across, width * 0.9f) && !Hits(mid, across, width * 0.5f);
        bool roomMinus = !Hits(hinge + toFree * 0.1f, -across, width * 0.9f) && !Hits(mid, -across, width * 0.5f);
        if (!roomPlus && !roomMinus)
            return null;
        bool plus = roomPlus && roomMinus
            ? (toModel * _body.GlobalPosition - centre).Dot(across) < 0   // both free: away from the character
            : roomPlus;
        // A +90° turn about up takes the leaf's direction to up × it: the sign that sends it to the chosen side. Swung turns
        // about the part's parent's up, which has the model's handedness (placed fixtures aren't mirrored).
        float sign = Vector3.Up.Cross(toFree).Dot(plus ? across : -across) > 0 ? 1 : -1;
        return (toWorld * hinge, sign * Mathf.Pi / 2);
    }

    // Which end of the leaf its handle is at (-1 = the −axis end, +1 = the +axis end), or null when none is clear (ours).
    // The leaf's faces are the across planes (to 5 mm) whose points span most of the width; the handle is the piece that
    // stands out furthest from them (at least 2 cm), small in both directions (a quarter of the width and of the height at
    // most, so not a strap or a batten), and away from the middle.
    private static int? HandleEnd(Node3D part, Transform3D toModel, Vector3 centre, Vector3 axis, Vector3 across, float width,
        float height)
    {
        var pts = new System.Collections.Generic.List<(float Along, float Across, float Up)>();
        foreach (Node n in Descendants(part))
        {
            if (n is not MeshInstance3D mi || !mi.IsVisibleInTree() || mi.Mesh is not Mesh mesh
                || mi.Name.ToString().StartsWith("eod", System.StringComparison.Ordinal))
                continue;
            Transform3D t = toModel * mi.GlobalTransform;
            for (int s = 0; s < mesh.GetSurfaceCount(); s++)
                foreach (Vector3 v in mesh.SurfaceGetArrays(s)[(int)Mesh.ArrayType.Vertex].AsVector3Array())
                {
                    Vector3 p = t * v - centre;
                    pts.Add((p.Dot(axis), p.Dot(across), p.Y));
                }
        }
        const float Bin = 0.005f;
        var spans = new System.Collections.Generic.Dictionary<int, (float Lo, float Hi)>();
        foreach (var p in pts)
        {
            int k = Mathf.RoundToInt(p.Across / Bin);
            spans[k] = spans.TryGetValue(k, out var r) ? (Mathf.Min(r.Lo, p.Along), Mathf.Max(r.Hi, p.Along)) : (p.Along, p.Along);
        }
        float lo = float.MaxValue, hi = float.MinValue;
        foreach ((int k, var r) in spans)
            if (r.Hi - r.Lo >= 0.8f * width)
            {
                lo = Mathf.Min(lo, k * Bin);
                hi = Mathf.Max(hi, k * Bin);
            }
        if (lo > hi)
            return null;   // no face found
        float Out(float a) => a < lo ? lo - a : a > hi ? a - hi : 0;
        (float Along, float Across, float Up) top = default;
        float most = 0;
        foreach (var p in pts)
            if (Out(p.Across) > most)
                (top, most) = (p, Out(p.Across));
        if (most < 0.02f)
            return null;
        float aLo = top.Along, aHi = top.Along, uLo = top.Up, uHi = top.Up;
        foreach (var p in pts)
            if (Out(p.Across) >= most / 2 && Mathf.Abs(p.Along - top.Along) < 0.3f * width && Mathf.Abs(p.Up - top.Up) < 0.3f * height)
            {
                aLo = Mathf.Min(aLo, p.Along);
                aHi = Mathf.Max(aHi, p.Along);
                uLo = Mathf.Min(uLo, p.Up);
                uHi = Mathf.Max(uHi, p.Up);
            }
        if (aHi - aLo > 0.25f * width || uHi - uLo > 0.25f * height)
            return null;
        float mid = (aLo + aHi) / 2;
        return mid < -0.1f * width ? -1 : mid > 0.1f * width ? 1 : null;
    }

    private static System.Collections.Generic.IEnumerable<Node> Descendants(Node root)
    {
        var stack = new System.Collections.Generic.Stack<Node>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            Node n = stack.Pop();
            yield return n;
            foreach (Node c in n.GetChildren())
                stack.Push(c);
        }
    }

    private static void SetDoorFade(Node3D part, float transparency)
    {
        foreach (Node n in Descendants(part))
            if (n is GeometryInstance3D g)
                g.Transparency = transparency;
    }

    private static float DoorFade(Node3D part)
    {
        foreach (Node n in Descendants(part))
            if (n is GeometryInstance3D g)
                return g.Transparency;
        return 0;
    }

    // --door ID[,ID...]: toggle those doors locally once they are loaded (as an offline click), to see them open.
    private void DevToggleDoors(uint[] ids, int triesLeft = 60)
    {
        GetTree().CreateTimer(1).Timeout += () =>
        {
            var left = new System.Collections.Generic.List<uint>();
            foreach (uint id in ids)
                if (TryDoor(id, out Node3D model, out string door))
                {
                    foreach (Node3D part in DoorParts(model, door))
                        foreach (Node n in Descendants(part))
                            if (n is MeshInstance3D mi && mi.IsVisibleInTree())
                            {
                                (float x, float y, float z) = ToRegion(mi.GlobalTransform * mi.GetAabb().GetCenter());
                                Log.Print($"[world] --door {id}: {mi.Name} at {x:0} {y:0} {z:0}");
                            }
                    OnDoorChanged(new DaocProtocol.Packets.DoorState(id, DaocProtocol.Packets.DoorState.Toggle, 0, 0xFF));
                }
                else
                    left.Add(id);
            if (left.Count > 0 && triesLeft > 0)
                DevToggleDoors(left.ToArray(), triesLeft - 1);
            else if (left.Count > 0)
                Log.Print($"[world] --door: not loaded: {string.Join(",", left)}");
        };
    }
}
