// SPDX-License-Identifier: GPL-3.0-or-later
//
// NifFile: the particle systems of a model, from either reader's blocks (NifParticles). A particle shape takes its texture
// and blend from its own properties or, failing those, its nearest parent's (properties apply to a whole subtree), and is
// skipped when it or a parent is hidden.

using System.Numerics;

namespace DaocAssets.Nif;

public static partial class NifFile
{
    // 4.x: every block's world transform from the root, its parent, and the shapes found.
    private static List<NifParticleSystem> Particles4x(ReadOnlySpan<byte> bytes, Block[] blocks)
    {
        if (!blocks.Any(b => NifParticleReader.IsParticleShape(b.Type)))
            return [];
        var world = new Dictionary<int, Matrix4x4>();
        var parent = new Dictionary<int, int>();
        var stack = new Stack<(int, Matrix4x4, int)>();
        stack.Push((0, Matrix4x4.Identity, -1));
        while (stack.Count > 0)
        {
            (int i, Matrix4x4 up, int from) = stack.Pop();
            if (i < 0 || i >= blocks.Length || world.ContainsKey(i))
                continue;
            Matrix4x4 w = ToMatrix(blocks[i].Local) * up;
            world[i] = w;
            parent[i] = from;
            foreach (int c in blocks[i].Children)
                stack.Push((c, w, i));
        }

        (string? Texture, ushort Alpha) Look(int i)
        {
            string? texture = null;
            ushort alpha = 0;
            for (int n = i, guard = 0; n >= 0 && guard++ < 256; n = parent.GetValueOrDefault(n, -1))
                foreach (int p in blocks[n].Props)
                {
                    if (p < 0 || p >= blocks.Length) continue;
                    Block prop = blocks[p];
                    if (texture is null && prop.Type == "NiTexturingProperty" && prop.BaseTextureRef >= 0 && prop.BaseTextureRef < blocks.Length)
                    {
                        texture = blocks[prop.BaseTextureRef].TextureFile ?? blocks[prop.BaseTextureRef].Embedded;
                        if (texture is not null)
                            MarkTexture(blocks, p, prop.BaseTextureRef);
                    }
                    if (alpha == 0 && prop.Type == "NiAlphaProperty")
                    {
                        alpha = (ushort)(prop.AlphaFlags | 0x8000);   // marked present, even with blending off
                        NifUse.Mark(p, "particle alpha");
                    }
                }
            return (texture, (ushort)(alpha & 0x7FFF));
        }

        bool Hidden(int i)
        {
            for (int n = i, guard = 0; n >= 0 && guard++ < 256; n = parent.GetValueOrDefault(n, -1))
                if (IsHidden(blocks[n].Flags))
                    return true;
            return false;
        }

        object? Raw(int i) { NifUse.Mark(i, "particle chain"); return i >= 0 && i < blocks.Length ? blocks[i].Particle : null; }
        int Next(int i) => i >= 0 && i < blocks.Length ? blocks[i].NextRef : -1;
        int Vis(int i)
        {
            for (int n = i, guard = 0; n >= 0 && guard++ < 256; n = parent.GetValueOrDefault(n, -1))
                if (NifParticleReader.FindVisController(blocks[n].Controller, Raw, Next) is >= 0 and int v)
                    return v;
            return -1;
        }

        var shapes = new List<NifParticleReader.Shape>();
        for (int i = 0; i < blocks.Length; i++)
            if (NifParticleReader.IsParticleShape(blocks[i].Type) && world.TryGetValue(i, out Matrix4x4 w))
            {
                NifUse.Mark(i, "particles");
                (string? texture, ushort alpha) = Look(i);
                shapes.Add(new NifParticleReader.Shape(blocks[i].Name, w, blocks[i].Controller, Hidden(i), texture, alpha, Vis(i), i));
            }

        // A mesh particle's card: the shape's geometry spans, its texture and blend.
        var meshLooks = new Dictionary<int, NifParticleMeshLook?>();
        byte[] data = bytes.ToArray();
        NifParticleMeshLook? MeshLook(int i)
        {
            if (meshLooks.TryGetValue(i, out NifParticleMeshLook? known))
                return known;
            meshLooks[i] = null;   // a node seen once (no loops)
            NifParticleMeshLook? look = null;
            if (i >= 0 && i < blocks.Length && blocks[i].Type is "NiTriShape" or "NiTriStrips"
                && ReadGeometryAt(data, blocks, blocks[i].DataRef) is { Vertices.Length: > 0 } g)
            {
                (string? texture, ushort alpha) = Look(i);
                look = Spans(g.Vertices.Select(v => v * blocks[i].Local.Scale), texture, alpha);
            }
            else if (i >= 0 && i < blocks.Length)
                // A node holding the card (a billboard node, as the particle meshes usually are): its first shape's, with the
                // node's texture and blend when the shape has none.
                foreach (int child in blocks[i].Children)
                    if (MeshLook(child) is { } found)
                    {
                        (string? texture, ushort alpha) = Look(i);
                        look = found with { Texture = found.Texture ?? texture, AlphaFlags = found.AlphaFlags != 0 ? found.AlphaFlags : alpha };
                        break;
                    }
            return meshLooks[i] = look;
        }
        return NifParticleReader.Assemble(shapes, Raw, Next, i => world.TryGetValue(i, out Matrix4x4 m) ? m : null, MeshLook);
    }

    // A card's two largest spans.
    private static NifParticleMeshLook Spans(IEnumerable<Vector3> vertices, string? texture, ushort alpha)
    {
        Vector3 lo = new(float.MaxValue), hi = new(float.MinValue);
        foreach (Vector3 v in vertices)
        {
            lo = Vector3.Min(lo, v);
            hi = Vector3.Max(hi, v);
        }
        float[] e = [hi.X - lo.X, hi.Y - lo.Y, hi.Z - lo.Z];
        Array.Sort(e);
        return new NifParticleMeshLook(e[2], e[1], texture, alpha);
    }

    // 10.1: the same from the decoded tree.
    private static List<NifParticleSystem> ParticlesGamebryo(Gb10File g)
    {
        Gb10Block[] blocks = g.Blocks!;
        if (!blocks.Any(b => b is not null && NifParticleReader.IsParticleShape(b.Type)))
            return [];
        Dictionary<int, Matrix4x4> world = WorldTransforms(g);
        var parent = new Dictionary<int, int>();
        for (int i = 0; i < blocks.Length; i++)
            if (blocks[i] is not null)
                foreach (int c in blocks[i].Children)
                    if (c >= 0 && c < blocks.Length)
                        parent.TryAdd(c, i);

        (string? Texture, ushort Alpha) Look(int i)
        {
            string? texture = null;
            ushort alpha = 0;
            for (int n = i, guard = 0; n >= 0 && guard++ < 256; n = parent.GetValueOrDefault(n, -1))
                foreach (int p in blocks[n].Props)
                {
                    if (p < 0 || p >= blocks.Length || blocks[p] is null) continue;
                    Gb10Block prop = blocks[p];
                    if (texture is null && prop.Type == "NiTexturingProperty" && prop.BaseSourceRef >= 0 && prop.BaseSourceRef < blocks.Length)
                    {
                        texture = blocks[prop.BaseSourceRef]?.TextureFile;
                        if (texture is not null)
                        {
                            NifUse.Mark(p, "particle texturing");
                            NifUse.Mark(prop.BaseSourceRef, "particle texture");
                        }
                    }
                    if (alpha == 0 && prop.Type == "NiAlphaProperty")
                    {
                        alpha = (ushort)(prop.AlphaFlags | 0x8000);
                        NifUse.Mark(p, "particle alpha");
                    }
                }
            return (texture, (ushort)(alpha & 0x7FFF));
        }

        bool Hidden(int i)
        {
            for (int n = i, guard = 0; n >= 0 && guard++ < 256; n = parent.GetValueOrDefault(n, -1))
                if ((blocks[n].Flags & 1) != 0)
                    return true;
            return false;
        }

        object? Raw(int i) { NifUse.Mark(i, "particle chain"); return i >= 0 && i < blocks.Length ? blocks[i]?.Particle : null; }
        int Next(int i) => i >= 0 && i < blocks.Length && blocks[i] is { } b ? b.NextController : -1;
        int Vis(int i)
        {
            for (int n = i, guard = 0; n >= 0 && guard++ < 256; n = parent.GetValueOrDefault(n, -1))
                if (NifParticleReader.FindVisController(blocks[n].Controller, Raw, Next) is >= 0 and int v)
                    return v;
            return -1;
        }

        var shapes = new List<NifParticleReader.Shape>();
        for (int i = 0; i < blocks.Length; i++)
            if (blocks[i] is { } b && NifParticleReader.IsParticleShape(b.Type) && world.TryGetValue(i, out Matrix4x4 w))
            {
                NifUse.Mark(i, "particles");
                (string? texture, ushort alpha) = Look(i);
                shapes.Add(new NifParticleReader.Shape(b.Name, w, b.Controller, Hidden(i), texture, alpha, Vis(i), i));
            }
        var seenMesh = new HashSet<int>();
        NifParticleMeshLook? MeshLook(int i)
        {
            if (i < 0 || i >= blocks.Length || blocks[i] is null || !seenMesh.Add(i))
                return null;
            if (blocks[i] is { Type: "NiTriShape" or "NiTriStrips" } shape)
            {
                if (shape.DataRef < 0 || shape.DataRef >= blocks.Length || blocks[shape.DataRef] is not { Vertices.Length: > 0 } g)
                    return null;
                (string? texture, ushort alpha) = Look(i);
                return Spans(g.Vertices.Select(v => v * shape.Local.Scale), texture, alpha);
            }
            foreach (int child in blocks[i].Children)   // a node holding the card
                if (MeshLook(child) is { } found)
                {
                    (string? texture, ushort alpha) = Look(i);
                    return found with { Texture = found.Texture ?? texture, AlphaFlags = found.AlphaFlags != 0 ? found.AlphaFlags : alpha };
                }
            return null;
        }
        return NifParticleReader.Assemble(shapes, Raw, Next, i => world.TryGetValue(i, out Matrix4x4 m) ? m : null, MeshLook);
    }

    // Each system's moving nodes: the nearest mover at or above its particle shape (it rides on it), and the nearest at or
    // above its emitter when that is another (its emitter moves on its own: a trail).
    private static List<NifParticleSystem> WithMovers(List<NifParticleSystem> systems, DoorScan doors, Func<int, int[]> children)
    {
        if (systems.Count == 0 || doors.MoverOf.Count == 0)
            return systems;
        var parent = new Dictionary<int, int>();
        // Parents of every block reachable from a mover (a mover's subtree is where its riders are).
        var todo = new Stack<int>(doors.MoverOf.Keys);
        while (todo.Count > 0)
        {
            int n = todo.Pop();
            foreach (int c in children(n))
                if (c >= 0 && parent.TryAdd(c, n))
                    todo.Push(c);
        }
        int At(int block)
        {
            for (int n = block, guard = 0; n >= 0 && guard++ < 256; n = parent.GetValueOrDefault(n, -1))
                if (doors.MoverOf.TryGetValue(n, out int m))
                    return m;
            return -1;
        }
        return systems.Select(s => At(s.ShapeBlock) is var ride && At(s.EmitterBlock) is var emit
            ? s with { Mover = ride, EmitterMover = emit != ride ? emit : -1 } : s).ToList();
    }
}
