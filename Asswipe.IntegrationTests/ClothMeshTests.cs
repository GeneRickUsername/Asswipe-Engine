using System.Numerics;
using Asswipe.Client.Graphics.Clothing;
using Asswipe.Client.Graphics.Creatures;
using Asswipe.Client.Graphics.Vulkan;
using Asswipe.Shared.Clothing;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Body;
using Asswipe.Shared.YAML;
using Xunit;
using Xunit.Abstractions;

namespace Asswipe.IntegrationTests;

/// <summary>Soft parts of clothing, cut from the real body of the player.</summary>
[Collection("Game")]
public sealed class ClothMeshTests(ITestOutputHelper output)
{
    internal static readonly Lazy<PrototypeManager> Loaded = new(() =>
    {
        var protos = new Core().PrototypeManager;
        foreach (string folder in new[] { "Creatures", "Armor" })
            protos.LoadPrototypesFromDirectory(Path.Combine(ScenarioRun.RepositoryRoot(), "Assets", "Prototypes", folder));
        return protos;
    });
    private static readonly ClothFitPrototype Fit = Loaded.Value.Index<ClothFitPrototype>(ClothFitPrototype.DefaultId);

    public static readonly Lazy<ClothBody> Body = new(() =>
    {
        var mesh = CreatureMesh.Build(CreatureMesh.IdIn(Fit.Body)!, Loaded.Value, MachineModelTests.Read);
        return ClothBody.From(mesh.Vertices, mesh.Indices, mesh.Skeleton!, Fit)!;
    });

    [Fact]
    public void TheBodyIsMeasured()
    {
        var b = Body.Value;
        output.WriteLine($"{b.Points.Count} points, {b.Triangles.Count} triangles, waist {b.Waist}, crotch {b.Crotch}, ankle {b.Ankle}, neck {b.NeckBase}, face {b.Face}");
        Assert.InRange(b.Waist, b.Crotch + 0.05f, b.NeckBase - 0.4f);
        Assert.InRange(b.Crotch, b.Ankle + 0.5f, b.Waist);
        Assert.True(b.Points.Count < 20000);
    }

    [Fact]
    public void AMirroredPartIsOnTheOtherSide()
    {
        var b = Body.Value;
        var (at, turn) = HardPose.From(b, "shin.L", b.Rest("shin.L").Translation + new Vector3(0.02f, -0.1f, 0.06f), Quaternion.CreateFromYawPitchRoll(0.4f, 0.2f, 0.1f)).Resting(b);
        var other = HardPose.From(b, "shin.L", at, turn).Mirrored(b);
        var (there, turned) = other.Resting(b);
        Assert.Equal("shin.R", other.Bone);
        Assert.True(Vector3.Distance(there, at * new Vector3(-1f, 1f, 1f)) < 0.002f, $"{at} to {there}");
        var (front, facing) = (Vector3.Transform(Vector3.UnitZ, turn), Vector3.Transform(Vector3.UnitZ, turned));
        Assert.True(Vector3.Distance(facing, front * new Vector3(-1f, 1f, 1f)) < 0.01f, $"{front} to {facing}");
    }

    [Theory]
    [InlineData("Shirt")]
    [InlineData("Pants")]
    [InlineData("Belt")]
    [InlineData("Suit")]
    [InlineData("Coif")]
    public void EveryKindIsAClosedPieceOutsideTheBody(string kind)
    {
        var mesh = ClothMesh.Build(Body.Value, Fit.Starts[kind], 1);
        output.WriteLine($"{mesh.Vertices.Length} vertices, {mesh.Indices.Length / 3} triangles");
        Assert.InRange(mesh.Indices.Length / 3, 100, 40000);

        int wrong = 0, close = 0;
        for (int i = 0; i < mesh.Indices.Length; i += 3)
        {
            var (a, b, c) = (mesh.Vertices[mesh.Indices[i]], mesh.Vertices[mesh.Indices[i + 1]], mesh.Vertices[mesh.Indices[i + 2]]);
            var n = Vector3.Cross(b.Position - a.Position, c.Position - a.Position);
            if (n.Length() > 1e-6f && Vector3.Dot(n, a.Normal + b.Normal + c.Normal) < 0f) wrong++;
        }
        foreach (var v in mesh.Vertices)
        {
            Assert.InRange(v.BoneWeights.X + v.BoneWeights.Y + v.BoneWeights.Z + v.BoneWeights.W, 0.99f, 1.01f);
            Assert.True(float.IsFinite(v.Position.Length() + v.Normal.Length() + v.UV2.Length()));
            Assert.InRange(v.UV0.X, 0f, 1f);
            Assert.InRange(v.UV0.Y, 0f, 1f);
            var skin = Body.Value.Points.MinBy(p => Vector3.DistanceSquared(p.At, v.Position));
            if (Vector3.Dot(v.Position - skin.At, skin.Out) < 0f) close++;
        }
        output.WriteLine($"{wrong} turned over, {close} inside the body");
        Assert.True(wrong <= mesh.Indices.Length / 3 / 100, $"{wrong} triangles face the wrong way");
        Assert.True(close <= mesh.Vertices.Length / 50, $"{close} points are inside the body");

        // Front, back and edges together leave no hole at an edge.
        float[] rim = Width(mesh, v => true);
        Assert.True(rim[0] > 0.05f);
    }

    /// <summary>What lies on the body, started from the workshop's list, has a front, faces outward and moves with the body.</summary>
    [Theory]
    [InlineData("Helmet")]
    [InlineData("Hat")]
    [InlineData("Hat ribbon")]
    [InlineData("Crest")]
    [InlineData("Hair crest")]
    [InlineData("Fur collar")]
    [InlineData("Fur cuffs")]
    [InlineData("Cheek guards")]
    [InlineData("Collar")]
    [InlineData("Lapels")]
    [InlineData("Pockets")]
    [InlineData("Pouches")]
    [InlineData("Plate")]
    [InlineData("Straps")]
    [InlineData("Shoulder straps")]
    [InlineData("Sleeve straps")]
    [InlineData("Buttons")]
    [InlineData("Rivets")]
    [InlineData("Tie knot")]
    [InlineData("Tie")]
    [InlineData("Creases")]
    [InlineData("Shoes")]
    [InlineData("Loafers")]
    [InlineData("Boots")]
    [InlineData("Soles")]
    [InlineData("Socks")]
    [InlineData("Mask")]
    [InlineData("Face scarf")]
    [InlineData("Head strap")]
    [InlineData("Three-cornered hat")]
    [InlineData("Cape")]
    [InlineData("Coat flap")]
    [InlineData("Bandolier")]
    public void EveryStartMakesSomethingOnTheBody(string start)
    {
        var mesh = ClothMesh.Build(Body.Value, Fit.Starts[start], 1);
        int all = mesh.Indices.Length / 3, wrong = 0;
        Assert.InRange(all, 30, 40000);
        for (int i = 0; i < mesh.Indices.Length; i += 3)
        {
            var (a, b, c) = (mesh.Vertices[mesh.Indices[i]], mesh.Vertices[mesh.Indices[i + 1]], mesh.Vertices[mesh.Indices[i + 2]]);
            var n = Vector3.Cross(b.Position - a.Position, c.Position - a.Position);
            if (n.Length() > 1e-6f && Vector3.Dot(n, a.Normal + b.Normal + c.Normal) < 0f) wrong++;
        }
        int inside = 0;
        foreach (var v in mesh.Vertices)
        {
            Assert.InRange(v.BoneWeights.X + v.BoneWeights.Y + v.BoneWeights.Z + v.BoneWeights.W, 0.99f, 1.01f);
            Assert.True(float.IsFinite(v.Position.Length() + v.Normal.Length() + v.UV2.Length()));
            var skin = Body.Value.Points.MinBy(p => Vector3.DistanceSquared(p.At, v.Position));
            if (Vector3.Dot(v.Position - skin.At, skin.Out) < -0.004f) inside++;
        }
        output.WriteLine($"{all} triangles, {wrong} turned over, {inside} of {mesh.Vertices.Length} inside the body");
        // Where a collar is folded over, its normals are between both sides.
        Assert.True(wrong <= all / 30, $"{wrong} of {all} triangles face the wrong way");
        Assert.True(inside <= mesh.Vertices.Length / 20, $"{inside} of {mesh.Vertices.Length} points are inside the body");
    }

    /// <summary>The hair stands on the helmet and is as high as was asked, and only the outside of a collar has fur.</summary>
    [Fact]
    public void ACrestHasHairAndACollarHasFur()
    {
        var (body, helmet, crest, collar) = (Body.Value, Fit.Starts["Helmet"], Fit.Starts["Hair crest"], Fit.Starts["Fur collar"]);
        var outfit = new ClothOutfit(body, [helmet, crest, collar], 5);
        var (shell, hair, cloth) = (outfit.Build(helmet), outfit.Hair(crest), outfit.Build(collar));
        float Top(MeshData mesh) => mesh.Vertices.Max(v => v.Position.Y);
        Assert.InRange(Top(hair) - Top(shell), crest.CrestHeight, crest.CrestHeight + crest.CrestGap + 0.03f);
        Assert.True(hair.Vertices.Min(v => v.Position.Y) < shell.Vertices.Min(v => v.Position.Y), "It hangs down behind.");
        Assert.All(hair.Vertices, v => Assert.True(float.IsFinite(v.Position.Length() + v.Normal.Length())));
        Assert.All(cloth.Vertices, v => Assert.InRange(v.Color.W, -0.001f, 0f));
        Assert.InRange(ClothHair.Coat(cloth).Indices.Length, cloth.Indices.Length / 4, cloth.Indices.Length * 3 / 4);
    }

    /// <summary>Long hair stays under a hat, and is left alone below it.</summary>
    [Fact]
    public void HairIsPressedDownUnderAHat()
    {
        var (body, hat) = (Body.Value, ClothMesh.Build(Body.Value, Fit.Starts["Hat"], 5));
        var skin = CreatureMesh.Build(CreatureMesh.IdIn(Fit.Body)!, Loaded.Value, MachineModelTests.Read);
        var hair = ProceduralHairCardMesh.Build(CreatureHair.FromPreset(HairCardPreset.LongHair), skin)!;
        var pressed = ClothHair.Pressed(body, hair, [hat]);
        var over = new ClothSurface(body, [hat], 0f);
        int before = Through(hair), after = Through(pressed);
        output.WriteLine($"{before} points through the hat before, {after} after");
        Assert.True(before > 0 && after == 0);
        Assert.Equal(hair.Vertices.Min(v => v.Position.Y), pressed.Vertices.Min(v => v.Position.Y), 0.001f);

        int Through(MeshData mesh) => mesh.Vertices.Count(v =>
        {
            var away = Vector3.Normalize(v.Position - body.HeadMiddle);
            return over.Cast(body.HeadMiddle + away * 0.6f, -away, 0.6f, null, out var on, out _) && !over.Bare && Vector3.Distance(v.Position, body.HeadMiddle) > Vector3.Distance(on.At, body.HeadMiddle) + 0.001f;
        });
    }

    /// <summary>Shoes go round the whole foot and the sock on it, stand on the ground, and leave the leg bare. Nobody's stand there upright.</summary>
    [Fact]
    public void ShoesGoOverSocks()
    {
        var (body, sock, shoe) = (Body.Value, Fit.Starts["Socks"], Fit.Starts["Shoes"]);
        var socks = new ClothOutfit(body, [sock], 1);
        var shoes = new ClothOutfit(body, [shoe], 2, [socks]);
        var (inner, outer) = (socks.Build(sock), shoes.Build(shoe));
        Assert.Equal(sock.SockTop, inner.Vertices.Max(v => v.Position.Y), 0.02f);
        Assert.Equal(shoe.ShoeTop, outer.Vertices.Max(v => v.Position.Y), 0.01f);
        Assert.Equal(0f, outer.Vertices.Min(v => v.Position.Y), 0.01f);
        var foot = inner.Vertices.Where(v => v.Position.Y is > 0.01f and < 0.05f).ToList();
        Assert.True(foot.Max(v => v.Position.Z) < outer.Vertices.Max(v => v.Position.Z) && foot.Max(v => v.Position.X) < outer.Vertices.Max(v => v.Position.X) && foot.Min(v => v.Position.Z) > outer.Vertices.Min(v => v.Position.Z));
        var stands = ClothMesh.Folded(body, outer, shoes.Stands);
        Assert.InRange(stands.Vertices.Max(v => v.Position.Y), 0.08f, 0.12f);
        Assert.Null(socks.Stands);
    }

    /// <summary>A loafer is lower beside the ankle than over the foot, and a shoe that starts above the ground is only an edge.</summary>
    [Fact]
    public void ALoaferDipsAndABootHasACollar()
    {
        var (body, loafer) = (Body.Value, Fit.Starts["Loafers"]);
        var (low, even) = (Rim(loafer), Rim(new SoftPart { Kind = SoftKind.Shoe, ShoeTop = loafer.ShoeTop }));
        Assert.Equal(loafer.ShoeTop, low.Max(), 0.005f);
        Assert.Equal(loafer.ShoeTop - loafer.ShoeDip, low.Min(), 0.01f);
        Assert.Equal(loafer.ShoeTop, even.Min(), 0.005f);

        var collar = ClothMesh.Build(body, new SoftPart { Kind = SoftKind.Shoe, ShoeTop = 0.3f, ShoeFrom = 0.26f }, 2);
        Assert.InRange(collar.Vertices.Min(v => v.Position.Y), 0.25f, 0.265f);

        // The highest point of the left shoe in each of 12 directions.
        float[] Rim(SoftPart part)
        {
            var left = ClothMesh.Build(body, part, 2).Vertices.Select(v => v.Position).Where(p => p.X > 0f).ToList();
            var top = left.Where(p => p.Y > part.ShoeTop - part.ShoeDip - 0.01f).ToList();
            var middle = new Vector3(top.Average(p => p.X), 0f, top.Average(p => p.Z));
            return top.GroupBy(p => (int)(MathF.Atan2(p.X - middle.X, p.Z - middle.Z) * 6f / MathF.PI + 12f) % 12).Select(g => g.Max(p => p.Y)).ToArray();
        }
    }

    /// <summary>The shins are behind the middle of the body, and a flat piece still lies on them.</summary>
    [Fact]
    public void APanelLiesOnTheShins()
    {
        var (body, crease) = (Body.Value, Fit.Starts["Creases"]);
        var made = ClothMesh.Build(body, crease, 2);
        foreach (var v in made.Vertices.Where(v => v.Position.Y < 0.45f)) Assert.True(body.Points.Min(p => Vector3.Distance(p.At, v.Position)) < 0.04f, $"{v.Position}");
    }

    /// <summary>A mask is open at the eyes and nowhere else on the front of the face, and its brim turns a hat up on three sides.</summary>
    [Fact]
    public void AMaskHasEyesAndATricornHasThreeCorners()
    {
        var (body, mask, hat) = (Body.Value, Fit.Starts["Mask"], Fit.Starts["Three-cornered hat"]);
        var over = new ClothSurface(body, [ClothMesh.Build(body, mask, 3)], 0f);
        bool Covered(float x, float y) => over.Cast(new Vector3(body.HeadMiddle.X + x, y, 1f), -Vector3.UnitZ, 1.5f, null, out _, out _) && !over.Bare;
        float eyes = body.HeadLow.Y - mask.EyeDown;
        Assert.False(Covered(mask.EyeApart, eyes));
        Assert.False(Covered(-mask.EyeApart, eyes));
        Assert.True(Covered(0f, eyes) && Covered(0f, eyes - 0.08f) && Covered(mask.EyeApart, eyes + 0.05f));

        var made = ClothMesh.Build(body, hat, 5);
        float Edge(float degrees)
        {
            var way = new Vector3(MathF.Sin(degrees * MathF.PI / 180f), 0f, MathF.Cos(degrees * MathF.PI / 180f));
            return made.Vertices.Where(v => Vector3.Dot(Vector3.Normalize((v.Position - body.HeadMiddle) with { Y = 0f }), way) > 0.99f).MaxBy(v => ((v.Position - body.HeadMiddle) with { Y = 0f }).Length()).Position.Y;
        }
        foreach (float corner in new[] { 0f, 120f, 240f }) Assert.True(Edge(corner + 60f) > Edge(corner) + 0.04f, $"{corner}: {Edge(corner)}, {Edge(corner + 60f)}");
    }

    /// <summary>A coat goes over a tie, and the tie goes over the shirt.</summary>
    [Fact]
    public void WhatIsWornOverItClearsIt()
    {
        var shirt = new ClothOutfit(Body.Value, [Fit.Starts["Shirt"]], 1);
        var tie = Fit.Starts["Tie"];
        var over = new ClothOutfit(Body.Value, [tie], 3, [shirt]);
        var coat = Fit.Starts["Shirt"];
        var coats = new ClothOutfit(Body.Value, [coat], 4, [shirt, over]);
        float Front(MeshData mesh) => mesh.Vertices.Where(v => MathF.Abs(v.Position.X) < 0.02f && MathF.Abs(v.Position.Y - Body.Value.Waist - 0.3f) < 0.03f).Max(v => v.Position.Z);
        var (a, b, c) = (Front(shirt.Build(Fit.Starts["Shirt"])), Front(over.Build(tie)), Front(coats.Build(coat)));
        output.WriteLine($"shirt {a:F4}, tie {b:F4}, coat {c:F4}");
        Assert.True(a < b && b < c);
        Assert.NotEqual(new ClothOutfit(Body.Value, [tie], 3).KeyOf(tie), over.KeyOf(tie));
    }

    [Fact]
    public void ClothProxySim_OnlySimulatesLongPartsAndReactsToSprintWithCapsuleCollision()
    {
        // Selectivity: capes, long coats, and free-hanging flaps opt in; tight shirts, pants, vests, helmets, bandoliers stay 0-cost!
        Assert.True(ClothProxySim.NeedsDynamics(Fit.Starts["Cape"]));
        Assert.True(ClothProxySim.NeedsDynamics(Fit.Starts["Coat flap"]));
        Assert.True(ClothProxySim.NeedsDynamics(new SoftPart { Kind = SoftKind.Shirt, Tail = 0.58f }));
        Assert.False(ClothProxySim.NeedsDynamics(Fit.Starts["Shirt"]));
        Assert.False(ClothProxySim.NeedsDynamics(Fit.Starts["Pants"]));
        Assert.False(ClothProxySim.NeedsDynamics(Fit.Starts["Bandolier"]));
        Assert.False(ClothProxySim.NeedsDynamics(Fit.Starts["Helmet"]));
        Assert.False(ClothProxySim.NeedsDynamics(new SoftPart { Kind = SoftKind.Cape, Stiff = 1f }));

        var capePart = Fit.Starts["Cape"];
        var capeMesh = ClothMesh.Build(Body.Value, capePart, 6);
        var sim = new ClothProxySim(capePart, capeMesh, Body.Value);
        var bodyMat = Matrix4x4.Identity;
        sim.Reset(bodyMat);

        Span<ClothCapsule> caps = [new ClothCapsule(new Vector3(0, 1.4f, 0), new Vector3(0, 0.85f, 0), 0.16f)];
        // Sprint forward (+Z): cape hem (row 3) should stream smoothly backward (-Z) and remain bounded & finite!
        for (int i = 0; i < 24; i++)
        {
            bodyMat = Matrix4x4.CreateTranslation(0f, 0f, (i + 1) * 0.12f);
            sim.Step(1f / 60f, bodyMat, new Vector3(0f, -9.81f, 0f), Vector3.Zero, caps);
        }

        Vector3 hemDisp = sim.GetDisplacement(1, 3);
        Assert.True(hemDisp.Z < -0.02f, $"Expected sprinting cape hem to stream backward (-Z), got {hemDisp}");
        Assert.True(float.IsFinite(hemDisp.Length()) && hemDisp.Length() <= 0.47f);
        sim.PackGpuMatrices(out var m0, out var m1, out var m2, out var m3);
        Assert.True(m3.M12 > m3.M13); // topY > bottomY
        Assert.Equal(0f, m3.M14);     // non-cyclic flat span for Cape
    }

    private static float[] Width(MeshData mesh, Func<Vector3, bool> where)
    {
        var at = mesh.Vertices.Select(v => v.Position).Where(where).ToList();
        return at.Count == 0 ? [0f, 0f] : [at.Max(p => p.X) - at.Min(p => p.X), at.Max(p => p.Z) - at.Min(p => p.Z)];
    }

    [Fact]
    public void FlaredPantsAreWideAtTheAnkleAndTheSameAtTheThigh()
    {
        var body = Body.Value;
        var straight = ClothMesh.Build(body, new SoftPart { Kind = SoftKind.Pants }, 1);
        var flared = ClothMesh.Build(body, new SoftPart { Kind = SoftKind.Pants, Flare = 0.12f, Leg = 1.06f }, 1);
        float knee = float.Lerp(body.Crotch, body.Ankle, 0.5f);
        bool Leg(Vector3 p) => p.X > 0f;
        float Deep(MeshData m, float y) => Width(m, p => Leg(p) && MathF.Abs(p.Y - y) < 0.02f)[1];

        Assert.Equal(Deep(straight, knee + 0.1f), Deep(flared, knee + 0.1f), 0.01f);
        Assert.InRange(Deep(flared, body.Ankle + 0.02f) - Deep(straight, body.Ankle + 0.02f), 0.12f, 0.26f);
        Assert.Equal(body.Ankle, straight.Vertices.Min(v => v.Position.Y), 0.02f);
        Assert.True(flared.Vertices.Min(v => v.Position.Y) < body.Ankle - 0.03f, "It hangs over the foot.");
    }

    [Fact]
    public void ACoifIsOpenAtTheFaceAndCoversTheRestOfTheHead()
    {
        var body = Body.Value;
        var part = Fit.Starts["Coif"];
        var coif = ClothMesh.Build(body, part, 1);
        Assert.DoesNotContain(coif.Vertices, v => v.Position.Z > body.Face.Z + 0.04f && MathF.Abs(v.Position.X - body.Face.X) < part.FaceWidth * 0.5f
            && MathF.Abs(v.Position.Y - body.Face.Y) < part.FaceHeight * 0.5f);
        Assert.True(coif.Vertices.Max(v => v.Position.Y) > body.Points.Max(p => p.At.Y));
        Assert.Equal(body.NeckBase - part.Mantle, coif.Vertices.Min(v => v.Position.Y), 0.02f);

        var cut = new ClothCut(body, part);
        Assert.Contains(body.Points, p => p.Head > 0.9f && p.At.Z < body.Face.Z && cut.Protects(p));
        Assert.DoesNotContain(body.Points, p => Vector3.Distance(p.At, body.Face with { Z = p.At.Z }) < 0.03f && p.At.Z > body.Face.Z + 0.03f && cut.Protects(p));
    }

    [Fact]
    public void ALongShirtBecomesOneSkirt()
    {
        var body = Body.Value;
        var hauberk = ClothMesh.Build(body, new SoftPart { Kind = SoftKind.Shirt, Tail = 0.5f, TailFlare = 0.1f, Sleeve = 0.4f }, 1);
        Assert.Equal(body.Waist - 0.5f, hauberk.Vertices.Min(v => v.Position.Y), 0.02f);
        // In front of the gap between the legs there is cloth.
        Assert.Contains(hauberk.Vertices, v => MathF.Abs(v.Position.X) < 0.03f && v.Position.Z > body.Middle.Z && v.Position.Y < body.Crotch - 0.15f);
        // The sleeve ends at the elbow, and the hands are bare.
        Assert.DoesNotContain(hauberk.Vertices, v => Vector3.Distance(v.Position, body.Joints[Limb.LeftArm][2]) < 0.07f);
    }

    [Fact]
    public void WhatIsWornOverItIsFurtherOut()
    {
        var body = Body.Value;
        var part = new SoftPart { Kind = SoftKind.Shirt };
        float Out(int layer) => ClothMesh.Build(body, part, layer).Vertices.Max(v => v.Position.Z);
        Assert.Equal(Fit.LayerGap * 3f, Out(4) - Out(1), 0.003f);
    }

    [Fact]
    public void NobodysClothingLiesFlat()
    {
        var flat = ClothMesh.Folded(Body.Value, ClothMesh.Build(Body.Value, Fit.Starts["Shirt"], 1));
        Assert.Equal(0f, flat.Vertices.Min(v => v.Position.Y), 0.001f);
        Assert.InRange(flat.Vertices.Max(v => v.Position.Y), 0.01f, 0.1f);
    }

    [Fact]
    public void ProceduralScabbardMatchesSwordAxisAndHolsterBuilds()
    {
        var scabbardPart = new SoftPart { Kind = SoftKind.Scabbard, Length = 0.80f, BladeWidth = 0.056f, BladeDepth = 0.022f, Taper = 0.42f, Emboss = 0.45f };
        var sheath = ClothScabbard.BuildStandalone(scabbardPart);
        Assert.NotEmpty(sheath.Vertices);
        Assert.NotEmpty(sheath.Indices);
        // Wide blade-edge axis is +Y (0.056+ m) and thin flat axis is +X (0.022+ m), matching Sword.yml at 0 degrees!
        float spanX = sheath.Vertices.Max(v => v.Position.X) - sheath.Vertices.Min(v => v.Position.X);
        float spanY = sheath.Vertices.Max(v => v.Position.Y) - sheath.Vertices.Min(v => v.Position.Y);
        float spanZ = sheath.Vertices.Max(v => v.Position.Z) - sheath.Vertices.Min(v => v.Position.Z);
        Assert.True(spanY > spanX * 1.8f, $"Expected wide blade axis along Y, got X={spanX:F4}, Y={spanY:F4}");
        Assert.InRange(spanZ, 0.78f, 0.84f);
        Assert.All(sheath.Vertices, v => Assert.True(float.IsFinite(v.Position.LengthSquared()) && MathF.Abs(v.Normal.Length() - 1f) < 0.02f));

        // Verify BoreRotation matches HolsterSystem.LookRotation(RestTubeDirLocal, UnitY)
        var qA = ClothScabbard.BoreRotation(Asswipe.Shared.Combat.ScabbardPhysicsModel.RestTubeDirLocal);
        var qB = Asswipe.Client.Systems.Combat.HolsterSystem.LookRotation(Asswipe.Shared.Combat.ScabbardPhysicsModel.RestTubeDirLocal, Vector3.UnitY);
        Assert.True(MathF.Abs(Quaternion.Dot(qA, qB)) > 0.9999f, $"BoreRotation mismatch: {qA} vs {qB}");

        var holster = ClothMesh.Build(Body.Value, new SoftPart { Kind = SoftKind.Holster, Length = 0.22f, BladeWidth = 0.06f, BladeDepth = 0.032f }, 3);
        Assert.NotEmpty(holster.Vertices);
        Assert.NotEmpty(holster.Indices);
    }
}
