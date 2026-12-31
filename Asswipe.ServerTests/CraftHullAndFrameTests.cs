using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Shared.Craft;
using Xunit;

namespace Asswipe.ServerTests;

[Collection("Core")]
public sealed class CraftHullAndFrameTests
{
    [Fact]
    public void MetricUV2_HasUniformWorldTexelDensityAcrossStretchedAndSlopedPlates()
    {
        // A 1m x 1m square plate and a 5m x 1m stretched sloped plate must have identical UV2-per-metre scale!
        var square = HullPresets.CreateArmorPlate(width: 1.0f, height: 1.0f, thicknessMm: 40f);
        var stretched = HullPresets.CreateArmorPlate(width: 5.0f, height: 1.0f, thicknessMm: 40f);

        var sqMesh = HullCageMesher.BuildMesh(square);
        var stMesh = HullCageMesher.BuildMesh(stretched);

        float sqSpanU = MathF.Abs(sqMesh.SolidVertices[1].UV2.X - sqMesh.SolidVertices[0].UV2.X);
        float stSpanU = MathF.Abs(stMesh.SolidVertices[1].UV2.X - stMesh.SolidVertices[0].UV2.X);

        Assert.InRange(sqSpanU, 0.99f, 1.01f); // 1.0m plate / 1.0m tile = 1.0 UV2
        Assert.InRange(stSpanU, 4.99f, 5.01f); // 5.0m plate / 1.0m tile = 5.0 UV2 (NO stretching!)
    }

    [Fact]
    public void SlopedArmorPlate_BallisticRaycastIncreasesEffectiveThickness()
    {
        // Build a 60 mm RHA glacis tilted back at 45 degrees (normal = Normalize(0, 1, 1))
        var cage = new HullCage { SubdivisionLevel = 0 };
        cage.AddVertex(new Vector3(-1f, 0f, 1f));
        cage.AddVertex(new Vector3( 1f, 0f, 1f));
        cage.AddVertex(new Vector3( 1f, 1f, 0f));
        cage.AddVertex(new Vector3(-1f, 1f, 0f));
        cage.AddFace([0, 1, 2, 3], thicknessMm: 60f, material: HullMaterialKind.RolledHomogeneousArmor);

        // Horizontal shot traveling along -Z hits the 45-degree slope -> effective thickness ≈ 60 / cos(45°) ≈ 84.85 mm!
        Assert.True(cage.RaycastArmor(new Vector3(0f, 0.5f, 3f), -Vector3.UnitZ, 10f, out var hit));
        Assert.InRange(hit.NominalThicknessMm, 59.9f, 60.1f);
        Assert.InRange(hit.ImpactAngleDeg, 44.5f, 45.5f);
        Assert.InRange(hit.EffectiveThicknessMm, 84.0f, 85.8f);
    }

    [Fact]
    public void ShermanWeldedAndCastHulls_AndTurret_BuildHollowInteriorsWithOpenHatchesAndRimEdges()
    {
        var m4a3 = HullPresets.CreateShermanHull(castRounded: false);
        var m4a1 = HullPresets.CreateShermanHull(castRounded: true);
        var turret = HullPresets.CreateShermanTurret(castRounded: true);

        var m4a3Mesh = HullCageMesher.BuildMesh(m4a3, totalMaterialSlots: 4);
        var m4a1Mesh = HullCageMesher.BuildMesh(m4a1, totalMaterialSlots: 4);
        var turretMesh = HullCageMesher.BuildMesh(turret, totalMaterialSlots: 4);

        Assert.True(m4a3Mesh.SolidIndices.Count > 100);
        Assert.True(m4a1Mesh.SolidIndices.Count > m4a3Mesh.SolidIndices.Count, "Cast M4A1 (subdiv 2) should be smoother than welded M4A3 (subdiv 1).");
        Assert.True(m4a3Mesh.RimEdges.Any(r => r.Sector == HullSectorKind.Hatch), "Sherman hull must expose climbable hatch rim edges.");
        Assert.True(m4a3Mesh.RimEdges.Any(r => r.Sector == HullSectorKind.TurretRing), "Sherman hull must expose turret ring opening.");
        Assert.True(turretMesh.RimEdges.Any(r => r.Sector == HullSectorKind.MantletOpening), "Sherman turret must expose mantlet opening for mounted gun.");
        Assert.True(turretMesh.RimEdges.Any(r => r.Sector == HullSectorKind.Hatch), "Sherman turret must expose commander cupola hatch.");

        m4a3.ComputeMassProperties(out float massKg, out _, out _, out _);
        Assert.True(massKg > 3000f, $"Realistic armored steel tank hull should weigh > 3 tonnes (got {massKg:F1} kg).");
        Assert.True(m4a3.ComputeEnclosedVolume() > 6f, "Tank hull must enclose real crew interior volume.");
    }

    [Fact]
    public void PlaneFuselageBoatHullAndStationRing_GenerateGlassOpeningsAndUniformMesh()
    {
        var planeSmooth = HullPresets.CreatePlaneFuselage(smooth: true, canopyGlass: true);
        var planeHard = HullPresets.CreatePlaneFuselage(smooth: false, canopyGlass: true);
        var boat = HullPresets.CreateBoatHull(hardChine: true);
        var ring = HullPresets.CreateStationRing(majorRadius: 12f, segments: 12, smooth: true);

        var planeSmoothMesh = HullCageMesher.BuildMesh(planeSmooth);
        var planeHardMesh = HullCageMesher.BuildMesh(planeHard);
        var boatMesh = HullCageMesher.BuildMesh(boat);
        var ringMesh = HullCageMesher.BuildMesh(ring);

        Assert.True(planeSmoothMesh.GlassIndices.Count > 0, "Plane fuselage canopy sector must emit refractive glass mesh.");
        Assert.True(planeSmoothMesh.SolidIndices.Count > planeHardMesh.SolidIndices.Count);
        Assert.True(boatMesh.RimEdges.Any(r => r.Sector == HullSectorKind.Open), "Open boat deck must expose climbable gunwale rims.");
        Assert.True(ringMesh.GlassIndices.Count > 0 && ringMesh.RimEdges.Any(r => r.Sector == HullSectorKind.Hatch),
            "Closed-loop station ring must include viewport glass and airlock hatches.");
    }

    [Fact]
    public void FrameGraph_BuildsContinuousBeamsWithMetricUV2AndClimbableRails()
    {
        var frame = FrameGraph.CreateChassisBox(new Vector3(-1f, 0f, -2f), new Vector3(1f, 1.2f, 2f), radius: 0.05f, BeamProfile.RoundTube);
        // Add diagonal roll-cage brace
        int diag = frame.AddBeam(new Vector3(-1f, 0f, -2f), new Vector3(1f, 1.2f, 2f), radius: 0.04f, BeamProfile.GrabRail);
        Assert.True(diag >= 0);

        var mesh = frame.BuildMesh(totalMaterialSlots: 2);
        Assert.Equal(13, frame.Beams.Count);
        Assert.Equal(13, mesh.Colliders.Count);
        Assert.Equal(13, mesh.RimEdges.Count);
        Assert.True(mesh.SolidIndices.Count > 0);
        frame.ComputeMassProperties(out float massKg, out _);
        Assert.True(massKg > 50f);
    }

    [Fact]
    public void HullCage_FaceAndVertexPainting_EncodesUV1MaterialSlotsAndVertexTint()
    {
        var plate = HullPresets.CreateArmorPlate(2f, 2f, 40f);
        plate.PaintFace(0, materialSlot: 2, material: HullMaterialKind.CompositeArmor);
        plate.PaintVertex(0, new Vector4(0.8f, 0.7f, 0.6f, 1f));

        var mesh = HullCageMesher.BuildMesh(plate, totalMaterialSlots: 4);
        Assert.InRange(mesh.SolidVertices[0].UV1.X, (2.5f / 4f) - 1e-4f, (2.5f / 4f) + 1e-4f);
        Assert.Equal(0.8f, mesh.SolidVertices[0].Color.X);
    }

    [Fact]
    public void CraftDesign_RoundTripsCustomHullAndFrameDataWithoutLoss()
    {
        var sherman = HullPresets.CreateShermanHull(castRounded: true);
        sherman.PaintFace(0, materialSlot: 3, material: HullMaterialKind.CompositeArmor);
        sherman.SetFaceThickness(0, 88f);
        sherman.SetFaceSector(1, HullSectorKind.Glass);
        sherman.PaintVertex(0, new Vector4(0.65f, 0.70f, 0.75f, 1f));

        string json = CraftDesign.SerializeHull(sherman);
        var restored = CraftDesign.DeserializeHull(json);
        Assert.NotNull(restored);
        Assert.Equal(sherman.SubdivisionLevel, restored!.SubdivisionLevel);
        Assert.Equal(sherman.Vertices.Count, restored.Vertices.Count);
        Assert.Equal(sherman.Faces.Count, restored.Faces.Count);
        Assert.Equal(88f, restored.Faces[0].ThicknessMm, 2);
        Assert.Equal(3, restored.Faces[0].MaterialSlot);
        Assert.Equal(HullMaterialKind.CompositeArmor, restored.Faces[0].Material);
        Assert.Equal(HullSectorKind.Glass, restored.Faces[1].Sector);
        Assert.Equal(0.65f, restored.Vertices[0].Color.X, 2);

        var frame = CraftDesign.CreateFramePreset("ChassisBox");
        string fJson = CraftDesign.SerializeFrame(frame);
        var fRestored = CraftDesign.DeserializeFrame(fJson);
        Assert.NotNull(fRestored);
        Assert.Equal(frame.Nodes.Count, fRestored!.Nodes.Count);
        Assert.Equal(frame.Beams.Count, fRestored.Beams.Count);
    }

    [Fact]
    public void CraftFrameBuilder_InGameFrameTubesSnapsAndChainsBeamsIntoOneChassis()
    {
        using var world = Arch.Core.World.Create();
        var a = new Silk.NET.Maths.Vector3D<double>(0, 0, 0);
        var b = new Silk.NET.Maths.Vector3D<double>(2.0, 0, 0);
        var c = new Silk.NET.Maths.Vector3D<double>(2.0, 0, 3.0);

        Assert.True(CraftFrameBuilder.TryPlaceBeam(world, a, b, BeamProfile.SquareTruss, out var frame1, out _));
        // Placing second beam slightly near node B snaps onto the exact same FrameGraph chassis!
        Assert.True(CraftFrameBuilder.TryPlaceBeam(world, b + new Silk.NET.Maths.Vector3D<double>(0.05, 0, 0), c, BeamProfile.RoundTube, out var frame2, out _));
        Assert.Equal(frame1, frame2);

        var fg = frame1.Get<Asswipe.Shared.Components.Craft.FrameGraphComponent>();
        Assert.NotNull(fg.Graph);
        Assert.Equal(3, fg.Graph!.Nodes.Count);
        Assert.Equal(2, fg.Graph.Beams.Count);
    }

    [Fact]
    public void CraftInterior_HatchRimHoldsAndCompartmentVolumeSealProperly()
    {
        using var world = Arch.Core.World.Create();
        var sherman = HullPresets.CreateShermanHull(castRounded: false);
        var hull = world.Create(
            new Asswipe.Shared.Components.TransformComponent { Position = Silk.NET.Maths.Vector3D<double>.Zero, Rotation = Quaternion.Identity, Scale = Vector3.One },
            new Asswipe.Shared.Components.Craft.HullCageComponent { Cage = sherman, Collide = true });

        var mesh = HullCageMesher.BuildMesh(sherman);
        var hatchRim = mesh.RimEdges.First(r => r.Sector == HullSectorKind.Hatch);
        var probe = new Silk.NET.Maths.Vector3D<double>((hatchRim.A.X + hatchRim.B.X) * 0.5, (hatchRim.A.Y + hatchRim.B.Y) * 0.5 + 0.1, (hatchRim.A.Z + hatchRim.B.Z) * 0.5);

        Assert.True(Asswipe.Shared.Systems.Craft.CraftInteriorSystem.TryFindRimHold(world, probe, 0.5f, out var holdWorld, out _),
            "Open/hatch coaming rim must provide a climbable hold for the ipsilateral climbing system.");
        Assert.True((holdWorld - probe).Length < 0.25);

        // Verify enclosed interior volume > 3 m^3 for a hollow tank hull
        Assert.True(sherman.ComputeEnclosedVolume() > 3.0f);
    }

    [Fact]
    public void ProceduralRunningGear_TracksWheelsWingsAndPipesBuildAndSimulate()
    {
        var shermanTrack = new ProceduralTrackAssembly
        {
            Length = 4.6f, TrackWidth = 0.48f, RoadWheelCount = 6,
            RoadWheelRadius = 0.28f, SuspensionKind = TrackSuspensionKind.VVSSBogie
        };
        var tMesh = shermanTrack.BuildMesh(6);
        Assert.True(tMesh.SolidIndices.Count > 500);
        Assert.True(shermanTrack.Spline.TotalLength > 8.5f);
        Assert.True(shermanTrack.ComputeMassKg() > 200f);

        // Interleaved road wheels (Tiger-style)
        shermanTrack.SuspensionKind = TrackSuspensionKind.Interleaved;
        shermanTrack.RoadWheelCount = 8;
        var tigerMesh = shermanTrack.BuildMesh(6);
        Assert.True(tigerMesh.SolidIndices.Count > tMesh.SolidIndices.Count);

        var wing = new ProceduralWingAssembly { Span = 4.0f, RootChord = 1.8f, TipChord = 0.9f, SweepDeg = 18f };
        wing.ComputeAerodynamics(out float area, out float ar, out float slope);
        Assert.InRange(area, 5.3f, 5.5f);
        Assert.True(ar > 2.5f && slope > 3.0f);
        Assert.True(wing.BuildMesh(6).SolidIndices.Count > 24);

        var pipes = new ContinuousPipeGraph();
        int seg = pipes.AddPipe(Vector3.Zero, new Vector3(0, 0, 2f), 0.06f);
        Assert.True(seg >= 0);
        pipes.Nodes[0].PressureKpa = 400f;
        pipes.Nodes[1].PressureKpa = 100f;
        for (int s = 0; s < 20; s++) pipes.StepFlow(0.05f);
        Assert.True(pipes.Nodes[1].PressureKpa > 180f, "Pressure must equalize along continuous pipe segments.");
        Assert.True(pipes.BuildMesh(6).SolidIndices.Count > 0);
    }

    [Fact]
    public void TurretRing_SlewsElevatesAndMatesWeaponViaMountSocket()
    {
        var ring = new Asswipe.Shared.Components.Craft.TurretRingComponent
        {
            YawSpeedDegPerSec = 30f,
            PitchSpeedDegPerSec = 15f,
            MinPitchDeg = -10f,
            MaxPitchDeg = 25f,
            TrunnionLocalOffset = new Vector3(0f, 0.42f, 0.88f)
        };

        // Traverse +90 deg and attempt +40 deg pitch (must clamp to MaxPitchDeg = +25 deg)
        Asswipe.Shared.Systems.Craft.TurretWeaponMountSystem.Slew(ref ring, yawInput: 1f, pitchInput: 1f, dt: 3.0f);
        Assert.InRange(ring.YawDeg, 89f, 91f);
        Assert.Equal(25f, ring.PitchDeg, 2);

        // Compute mounted weapon pose using trunnion Mount socket (0, 0, 0)
        var turretPos = new Silk.NET.Maths.Vector3D<double>(10, 2, 5);
        var turretRot = Quaternion.CreateFromAxisAngle(Vector3.UnitY, ring.YawDeg * (MathF.PI / 180f));
        Asswipe.Shared.Systems.Craft.TurretWeaponMountSystem.ComputeMountedWeaponPose(
            turretPos, turretRot, in ring, Vector3.Zero, out var wPos, out var wRot);

        // Barrel +Z must now point along +X (yaw +90) and angled upward (+Y) due to +25 deg pitch!
        Vector3 muzzleDir = Vector3.Transform(Vector3.UnitZ, wRot);
        Assert.True(muzzleDir.X > 0.85f, "Turret +90 deg yaw must point barrel toward +X.");
        Assert.True(muzzleDir.Y > 0.35f, "Gun +25 deg elevation must pitch muzzle upward (+Y).");
        Assert.True((wPos - turretPos).Length > 0.8);
    }

    [Fact]
    public void AllCraftsAndPrototypes_LoadWithoutBlockGridAndIncludeShermanAndTankGun()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            if (Directory.Exists(Path.Combine(dir.FullName, "Assets", "Prototypes"))) { Directory.SetCurrentDirectory(dir.FullName); break; }

        var craftsDir = Path.Combine(Directory.GetCurrentDirectory(), "Assets", "Crafts");
        Assert.True(Directory.Exists(craftsDir), "Assets/Crafts directory must exist.");
        var craftFiles = Directory.GetFiles(craftsDir, "*.yml");
        Assert.Contains(craftFiles, f => Path.GetFileNameWithoutExtension(f).Equals("ShermanM4", StringComparison.OrdinalIgnoreCase));

        foreach (string file in craftFiles)
        {
            string raw = File.ReadAllText(file);
            Assert.DoesNotContain("BlockStation", raw, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("BlockLayout", raw, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("PipeLayout", raw, StringComparison.OrdinalIgnoreCase);
            var doc = Asswipe.Shared.Maps.MapSerializer.Load(file);
            Assert.NotEmpty(doc.Entities);
        }

        string tankGunYaml = File.ReadAllText(Path.Combine(Directory.GetCurrentDirectory(), "Assets", "Prototypes", "Weapons", "TankGun75mm.yml"));
        Assert.Contains("kind: Mount", tankGunYaml, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("SingleShot", tankGunYaml, StringComparison.OrdinalIgnoreCase);

        string tankGunItemYaml = File.ReadAllText(Path.Combine(Directory.GetCurrentDirectory(), "Assets", "Prototypes", "Entities", "Items", "Weapons", "TankGun75mmItem.yml"));
        Assert.Contains("TankShell75mm", tankGunItemYaml, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("weapon: TankGun75mm", tankGunItemYaml, StringComparison.OrdinalIgnoreCase);

        // Live PrototypeManager load verification: TankGun75mm must deserialize cleanly with Mount socket & procedural springs!
        using var core = new Asswipe.Shared.Engine.Core(server: true);
        core.Initialize(Path.Combine(Directory.GetCurrentDirectory(), "Assets", "Prototypes"));
        var tankGun = core.PrototypeManager.TryIndex<Asswipe.Shared.Prototypes.Combat.WeaponDefinitionPrototype>("TankGun75mm");
        Assert.NotNull(tankGun);
        Assert.NotNull(tankGun!.FindSocket(Asswipe.Shared.Prototypes.Combat.WeaponSocketKind.Mount));
        Assert.Equal(2, tankGun.ProceduralSprings.Count);
        Assert.True(core.PrototypeManager.HasEntityPrototype("TankGun75mmItem"));
        Assert.True(core.PrototypeManager.HasEntityPrototype("CraftHullShermanWelded"));
        Assert.True(core.PrototypeManager.HasEntityPrototype("CraftShermanTurretAssembly"));
        Assert.False(core.PrototypeManager.HasEntityPrototype("BlockStation"));
    }

    [Fact]
    public void CloseLookAndFirstPersonCamera_OriginatesFromEyeMidpointOrRemainingSingleEye()
    {
        using var core = new Asswipe.Shared.Engine.Core(server: true);
        var world = core.World;
        var root = world.Create(
            new Asswipe.Shared.Components.TransformComponent { Position = new Silk.NET.Maths.Vector3D<double>(10, 0, 5), Rotation = Quaternion.Identity, Scale = Vector3.One },
            new Asswipe.Shared.Components.Player.CharacterRigComponent { HeadBone = "head" });
        var head = world.Create(
            new Asswipe.Shared.Components.TransformComponent { Position = new Silk.NET.Maths.Vector3D<double>(0, 1.55, 0), Rotation = Quaternion.Identity, Scale = Vector3.One },
            new Asswipe.Shared.Components.ParentComponent { Parent = root },
            new Asswipe.Shared.Components.Bones.BoneComponent { BoneName = "head" });
        world.Add(root, new Asswipe.Shared.Components.Bones.SkeletonComponent { RootBone = head });
        world.Add(root, new Asswipe.Shared.Components.ChildrenComponent { Entities = [head] });
        var eyeL = world.Create(new Asswipe.Shared.Components.Body.OrganComponent { Id = "EyeL", Kind = Asswipe.Shared.Components.Body.OrganKind.Eye, Bone = "head", Offset = new Vector3( 0.048f, 0.13f, 0.08f), Health = 10f, MaxHealth = 10f });
        var eyeR = world.Create(new Asswipe.Shared.Components.Body.OrganComponent { Id = "EyeR", Kind = Asswipe.Shared.Components.Body.OrganKind.Eye, Bone = "head", Offset = new Vector3(-0.048f, 0.13f, 0.08f), Health = 10f, MaxHealth = 10f });
        world.Add(root, new Asswipe.Shared.Components.Body.BodyComponent { OrganEntities = [eyeL, eyeR] });

        var rig = root.Get<Asswipe.Shared.Components.Player.CharacterRigComponent>();
        // Both eyes intact -> exact midpoint for unarmed/B-menu (X = 10.0), and right eye for first-person weapons (X = 9.952)
        Assert.True(Asswipe.Shared.Items.CloseLookView.TryWorldEyes(root, in rig, out var midEye, preferRightEye: false));
        Assert.InRange(midEye.X, 9.999, 10.001);
        Assert.InRange(midEye.Y, 1.679, 1.681);
        Assert.InRange(midEye.Z, 5.079, 5.081);

        Assert.True(Asswipe.Shared.Items.CloseLookView.TryWorldEyes(root, in rig, out var rightEye, preferRightEye: true));
        Assert.InRange(rightEye.X, 9.951, 9.953);

        // If right eye is lost/destroyed -> both normal and weapon sighting fall back cleanly to the remaining left eye (X = 10.048)
        eyeR.Get<Asswipe.Shared.Components.Body.OrganComponent>().Health = 0f;
        Assert.True(Asswipe.Shared.Items.CloseLookView.TryWorldEyes(root, in rig, out var leftOnly, preferRightEye: false));
        Assert.InRange(leftOnly.X, 10.047, 10.049);
        Assert.True(Asswipe.Shared.Items.CloseLookView.TryWorldEyes(root, in rig, out var leftFallbackWeapon, preferRightEye: true));
        Assert.InRange(leftFallbackWeapon.X, 10.047, 10.049);
    }
}
