// SPDX-License-Identifier: GPL-3.0-or-later

using System.Numerics;
using DaocAssets.Nif;
using SharpGLTF.Schema2;

namespace DaocAssets.Tests;

/// <summary>
/// A camera-facing node (NiBillboardNode) reaches the exported model as a "bb&lt;mode&gt;__&lt;name&gt;" node at its pivot, its
/// +Z the way its meshes face at rest and +Y their up, with the meshes in its frame: the client turns that node to the
/// camera. A flat glow lying in the NIF's XY plane (Camelot's wall coronas) faces NIF +Z, glTF +Y.
/// </summary>
public sealed class BillboardExportTests
{
    // A 40 x 40 unit square in the NIF XY plane around (x, y, z), facing NIF +Z (counter-clockwise seen from above).
    private static NifMesh FlatGlow(string name, Vector3 at) => new()
    {
        Name = name, TextureFile = "glow.dds",
        Vertices = [at + new Vector3(-20, -20, 0), at + new Vector3(20, -20, 0), at + new Vector3(20, 20, 0), at + new Vector3(-20, 20, 0)],
        Triangles = [(0, 1, 2), (0, 2, 3)],
    };

    [Fact]
    public void ABillboardBecomesAFacingNodeAtItsPivot()
    {
        var pivot = new Vector3(400, -200, 160);
        var model = new NifModel
        {
            Version = new NifVersion(4, 2, 1, 0),
            Meshes = [FlatGlow("corona", pivot) with { Billboard = 0 }, FlatGlow("wall", Vector3.Zero)],
            Billboards = [new NifBillboard("!corona03", 0, Matrix4x4.CreateTranslation(pivot))],
        };
        ModelRoot gltf = GltfExporter.BuildScene(model).ToGltf2();

        Node facer = gltf.LogicalNodes.Single(n => n.Name == "bb0__!corona03");
        Vector3 expected = Vector3.Transform(pivot, GltfExporter.NifToGltfMatrix);
        Assert.Equal(expected.X, facer.LocalTransform.Translation.X, 4);
        Assert.Equal(expected.Y, facer.LocalTransform.Translation.Y, 4);
        Assert.Equal(expected.Z, facer.LocalTransform.Translation.Z, 4);
        // Its +Z axis is the glow's facing: NIF +Z = glTF +Y.
        Vector3 z = Vector3.Normalize(Vector3.TransformNormal(Vector3.UnitZ, facer.LocalMatrix));
        Assert.Equal(1f, z.Y, 3);

        // The glow hangs under it, centred on it and flat in its XY plane (z = 0 in the node's frame).
        Node glow = facer.VisualChildren.Single();
        Vector3[] positions = glow.Mesh.Primitives.Single().GetVertexAccessor("POSITION").AsVector3Array().ToArray();
        Assert.All(positions, p => Assert.Equal(0f, p.Z, 4));
        Assert.Equal(0f, positions.Average(p => p.X), 4);
        Assert.Equal(0f, positions.Average(p => p.Y), 4);

        // The plain mesh stays where it was.
        Assert.Contains(gltf.LogicalNodes, n => n.Name == "wall" && n.VisualParent is null);
    }

    [Fact]
    public void TheFacingNodeTakesTheNifNodesOwnAxes()
    {
        // A node turned 90 degrees about NIF Z: its local Y is NIF -X, its Z stays NIF Z (glTF +Y).
        Matrix4x4 rest = Matrix4x4.CreateRotationZ(MathF.PI / 2) * Matrix4x4.CreateTranslation(100, 0, 0);
        var model = new NifModel
        {
            Version = new NifVersion(4, 2, 1, 0),
            Meshes = [FlatGlow("glow", new Vector3(100, 0, 0)) with { Billboard = 0 }],
            Billboards = [new NifBillboard("glow", 1, rest)],
        };
        Node facer = GltfExporter.BuildScene(model).ToGltf2().LogicalNodes.Single(n => n.Name == "bb1__glow");
        Vector3 y = Vector3.Normalize(Vector3.TransformNormal(Vector3.UnitY, facer.LocalMatrix));
        Vector3 z = Vector3.Normalize(Vector3.TransformNormal(Vector3.UnitZ, facer.LocalMatrix));
        Vector3 nifY = Vector3.Normalize(Vector3.TransformNormal(new Vector3(rest.M21, rest.M22, rest.M23), GltfExporter.NifToGltfMatrix));
        Assert.Equal(nifY.X, y.X, 3);
        Assert.Equal(nifY.Z, y.Z, 3);
        Assert.Equal(1f, z.Y, 3);
    }
}
