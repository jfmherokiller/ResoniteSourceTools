using System.Numerics;
using System.Text;
using SourceFormats.Models;
using SourceGltf;
using SourceImport;

/// <summary>Bodies that maps leave to fall (prop_ragdoll): their jointed collision, and how they come to rest.</summary>
public sealed class RagdollTests
{
    [Fact]
    public void ReadsPartsAndJoints()
    {
        const string Text = """
            solid {
            "index" "0"
            "name" "hip"
            "mass" "8.5"
            }
            solid {
            "index" "1"
            "name" "knee"
            "mass" "4"
            }
            ragdollconstraint {
            "parent" "0"
            "child" "1"
            "xmin" "-10.5"
            "xmax" "20"
            "ymin" "0"
            "ymax" "0"
            "zmin" "-149"
            "zmax" "1"
            }
            """;
        var phy = PhyFile.Load([.. MapWorldTests.Phy(2, false, Vector3.Zero), .. MapWorldTests.Phy(1, false, new Vector3(5, 0, 0), new Vector3(0, 5, 0))[16..], .. Encoding.ASCII.GetBytes(Text)]);
        Assert.Equal(["hip", "knee"], phy.Parts.Select(p => p.Bone));
        Assert.Equal([1, 2], phy.Parts.Select(p => p.Hulls.Count));
        Assert.Equal([8.5f, 4], phy.Parts.Select(p => p.Mass));
        Assert.Equal(new(0, 1, new(-10.5f, 0, -149), new(20, 0, 1)), Assert.Single(phy.Joints));
        Assert.Empty(PhyFile.Load(MapWorldTests.Phy(1, false, Vector3.Zero)).Parts);
    }

    static Vector3[] Box(Vector3 low, Vector3 high) => [.. Enumerable.Range(0, 8).Select(i => new Vector3((i & 1) == 0 ? low.X : high.X, (i & 2) == 0 ? low.Y : high.Y, (i & 4) == 0 ? low.Z : high.Z))];

    /// <summary>A trunk with an arm that is a shoulder and an elbow, standing in the air.</summary>
    static LimpBody Body(params Vector3[][] walls)
    {
        LimpBody.Part Part(float x, float length, float thick) => new([Box(new(0, -thick, -thick), new(length, thick, thick))], 5, new Vector3(0, 0, 40) + new Vector3(x, 0, 0), Quaternion.Identity);
        return new([Part(0, 20, 4), Part(20, 12, 2), Part(32, 12, 2)],
            [new(0, 1, new(20, 0, 0), Quaternion.Identity, new(-40), new(40)), new(1, 2, new(12, 0, 0), Quaternion.Identity, new(0, 0, -100), new(0, 0, 0))], walls, []);
    }

    [Fact]
    public void ABodyFallsOntoTheFloorInOnePiece()
    {
        // A step under the trunk, so that the arm has to bend.
        var body = Body(Box(new(-200, -200, -10), new(200, 200, 0)), Box(new(-20, -40, 0), new(21, 40, 10)));
        var lies = Ragdolls.Fall(body)!;
        Assert.InRange(lies[0].At.Z, 12, 16);
        Assert.True(lies[2].At.Z < lies[0].At.Z - 1);
        foreach (var (at, turn) in lies.Zip(body.Parts).SelectMany(p => p.Second.Hulls[0].Select(v => (p.First.At + Vector3.Transform(v, p.First.Turn), p.First.Turn)))) Assert.True(at.Z > -0.5f, $"{at}");
        foreach (var j in body.Joints)
        {
            var (parent, child) = (lies[j.Parent], lies[j.Child]);
            Assert.True(Vector3.Distance(child.At, parent.At + Vector3.Transform(j.Pivot, parent.Turn)) < 1);
            var q = Quaternion.Conjugate(parent.Turn) * child.Turn;
            Vector3 angles = new Vector3(MathF.Atan2(q.X, q.W), MathF.Atan2(q.Y, q.W), MathF.Atan2(q.Z, q.W)) * 360 / MathF.PI;
            for (var i = 0; i < 3; i++) Assert.InRange(MathF.IEEERemainder(angles[i], 360), j.Min[i] - 8, j.Max[i] + 8);
        }
        Assert.Equal(lies, Ragdolls.Fall(body)); // the same every time
    }

    [Fact]
    public void WithoutAFloorItStays() => Assert.Null(Ragdolls.Fall(Body()));
}
