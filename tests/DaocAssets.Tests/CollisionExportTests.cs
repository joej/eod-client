// SPDX-License-Identifier: GPL-3.0-or-later

using DaocAssets.Nif;
using SharpGLTF.Schema2;

namespace DaocAssets.Tests;

/// <summary>
/// Collision volumes (shapes under "collidee", "collider", "collision …" nodes) reach the exported model as
/// "eodcollide_" nodes for the client to collide with, and climb volumes (under "climb…"/"sclimb…") as "eodcollide_climb_" /
/// "eodcollide_sclimb_" ones; other helpers (pick, shadow, a plain "ladder") still don't; the node-name rule keeps
/// "collisionswitch" (which holds visible parts) out.
/// </summary>
public sealed class CollisionExportTests
{
    private static NifMesh Tri(string name) => new()
    {
        Name = name, Vertices = [new(0, 0, 0), new(40, 0, 0), new(0, 0, 40)], Triangles = [(0, 1, 2)],
    };

    [Fact]
    public void ACollisionVolumeIsExportedUnderItsPrefixAndOtherHelpersAreNot()
    {
        var model = new NifModel
        {
            Version = new NifVersion(4, 2, 1, 0),
            Meshes =
            [
                Tri("wall") with { TextureFile = "stone.dds" },
                Tri("hull") with { Helper = true, Collision = true },
                Tri("ladder") with { Helper = true },                       // a "ladder" node: not climbed, not exported
                Tri("rungs") with { Helper = true, Climb = NifMesh.PlainClimb },
                Tri("wallclimb") with { Helper = true, Climb = NifMesh.WallClimb },
                Tri("tower") with { TextureFile = "stone.dds", Collision = true },   // drawn and solid
            ],
        };
        ModelRoot gltf = GltfExporter.BuildScene(model).ToGltf2();
        string[] nodes = gltf.LogicalNodes.Select(n => n.Name).ToArray();

        Assert.Contains(GltfExporter.CollisionPrefix + "hull", nodes);
        Assert.DoesNotContain(nodes, n => n.Contains("ladder"));
        Assert.Contains(GltfExporter.ClimbPrefix + "rungs", nodes);
        Assert.Contains(GltfExporter.WallClimbPrefix + "wallclimb", nodes);
        Assert.StartsWith(GltfExporter.CollisionPrefix, GltfExporter.ClimbPrefix);   // a climb volume is solid too
        Assert.Contains("wall", nodes);
        Assert.Contains("tower", nodes);   // a textured shape under a collision node stays a drawn one
        Mesh hull = gltf.LogicalNodes.Single(n => n.Name == GltfExporter.CollisionPrefix + "hull").Mesh;
        Assert.Equal(1, hull.Primitives.Single().GetIndices().Count / 3);
        Assert.Null(hull.Primitives.Single().GetVertexAccessor("NORMAL"));   // positions only
    }

    [Fact]
    public void ARiggedModelKeepsItsCollisionVolumes()
    {
        // A dungeon room with skinned chains (STONERoom06) took the rigged path, which dropped its walls' volumes.
        var model = new NifModel
        {
            Version = new NifVersion(4, 2, 2, 0),
            Joints = [new NifJoint { Name = "Bip01", Parent = -1, Local = System.Numerics.Matrix4x4.Identity }],
            Meshes =
            [
                Tri("chain") with { TextureFile = "metal.dds", SkinJoints = [(0, System.Numerics.Matrix4x4.Identity)], Skin = [[(0, 1f)], [(0, 1f)], [(0, 1f)]] },
                Tri("hull") with { Helper = true, Collision = true },
                Tri("rungs") with { Helper = true, Climb = NifMesh.PlainClimb },
                Tri("pick") with { Helper = true },
            ],
        };
        string[] nodes = GltfExporter.BuildScene(model).ToGltf2().LogicalNodes.Select(n => n.Name).ToArray();

        Assert.Contains(GltfExporter.CollisionPrefix + "hull", nodes);
        Assert.Contains(GltfExporter.ClimbPrefix + "rungs", nodes);
        Assert.DoesNotContain(nodes, n => n.Contains("pick"));
        Assert.Contains("chain", nodes);
    }

    [Theory]
    [InlineData("collidee", true)]
    [InlineData("collidee016", true)]
    [InlineData("collideeH", true)]
    [InlineData("collider fence", true)]
    [InlineData("collision tower", true)]
    [InlineData("collisionswitch", false)]
    [InlineData("pickee", false)]
    [InlineData("climb", false)]
    public void WhichNodesAreCollision(string name, bool collision) =>
        Assert.Equal(collision, NifFile.IsCollisionName(name));

    [Theory]
    [InlineData("climb", NifMesh.PlainClimb)]
    [InlineData("CLIMB", NifMesh.PlainClimb)]
    [InlineData("climb001", NifMesh.PlainClimb)]
    [InlineData("Climbs", NifMesh.PlainClimb)]
    [InlineData("sclimb", NifMesh.WallClimb)]
    [InlineData("!sclimb_visible_tier3_hib", 0)]   // a keep piece's visible branch, not a volume
    [InlineData("ladder", 0)]
    [InlineData("collidee", 0)]
    public void WhichNodesAreClimbed(string name, byte climb) =>
        Assert.Equal(climb, NifFile.ClimbOf(name));
}
