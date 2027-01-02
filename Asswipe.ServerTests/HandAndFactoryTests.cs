using System.Numerics;
using Asswipe.Engine;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Inventory;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Weapons;
using Asswipe.Shared.Editor;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Hands;
using Asswipe.Shared.Items;
using Asswipe.Shared.Machines;
using Asswipe.Shared.Maps;
using Asswipe.Shared.Prototypes;
using Asswipe.Shared.Prototypes.Combat;
using Asswipe.Shared.Prototypes.Hands;
using Asswipe.Shared.Systems.Movement;
using Asswipe.Shared.Weapons;
using Asswipe.Shared.YAML;
using Silk.NET.Maths;
using Xunit;

namespace Asswipe.ServerTests;

[Collection("Core")]
public sealed class HandAndFactoryTests
{
    [Fact]
    public void DefiniteHandPosition_ComputesAnchoredTargetAndMirrorsLeft()
    {
        var proto = new HandPositionPrototype
        {
            ID = "Test_Definite",
            HandBone = "hand.R",
            Mode = HandPositionMode.Definite,
            Position = new Vector3(0.20f, 0.10f, 0.30f),
            RotationDegrees = new Vector3(-20f, 15f, 10f),
            MirrorForLeftHand = true,
            Pole = new Vector3(0.35f, 1.0f, 0.05f),
            UseRotation = true,
            RigidGrip = true
        };

        var ctxR = new HandPositionMath.Context
        {
            RigPosition = Vector3.Zero,
            RigRotation = Quaternion.Identity,
            AnchorPosition = new Vector3(0f, 1.2f, 0f),
            AnchorRotation = Quaternion.Identity,
            HasAnchor = true,
            LeftHand = false
        };

        var right = HandPositionMath.Evaluate(proto, in ctxR);
        Assert.InRange(right.Position.X, 0.199f, 0.201f);
        Assert.InRange(right.Position.Y, 1.299f, 1.301f);
        Assert.InRange(right.Position.Z, 0.299f, 0.301f);
        Assert.True(right.Pole.HasValue);
        Assert.InRange(right.Pole!.Value.X, 0.349f, 0.351f);
        Assert.False(right.UseSpring);

        var ctxL = ctxR;
        ctxL.LeftHand = true;
        var left = HandPositionMath.Evaluate(proto, in ctxL);
        Assert.InRange(left.Position.X, -0.201f, -0.199f);
        Assert.InRange(left.Position.Y, 1.299f, 1.301f);
        Assert.InRange(left.Pole!.Value.X, -0.351f, -0.349f);
    }

    [Fact]
    public void ProceduralCursorPlane_ClampsToReachRadiusAndSpringsSmoothly()
    {
        var proto = new HandPositionPrototype
        {
            ID = "Test_Cursor",
            Mode = HandPositionMode.Procedural,
            Rule = HandProceduralRule.CursorPlane,
            ReachRadius = 0.25f,
            CursorPlaneOffset = 0.05f,
            SpringStiffness = 190f,
            SpringDamping = 22f
        };

        var ctx = new HandPositionMath.Context
        {
            RigRotation = Quaternion.Identity,
            FocusPosition = new Vector3(0f, 1.4f, 0.4f),
            FocusRotation = Quaternion.Identity,
            CursorRayOrigin = new Vector3(0f, 1.4f, 0.0f),
            CursorRayDirection = Vector3.Normalize(new Vector3(2.0f, 0f, 1.0f)), // far off to the right
            HasCursorRay = true
        };

        var res = HandPositionMath.Evaluate(proto, in ctx);
        Assert.True(res.UseSpring);
        float distFromFocus = Vector3.Distance(res.Position, ctx.FocusPosition);
        Assert.InRange(distFromFocus, 0.245f, 0.255f);

        Vector3 pos = ctx.FocusPosition;
        Vector3 vel = Vector3.Zero;
        for (int i = 0; i < 60; i++)
            HandPositionMath.StepSpring(ref pos, ref vel, res.Position, proto.SpringStiffness, proto.SpringDamping, 1f / 60f);
        Assert.True(Vector3.Distance(pos, res.Position) < 0.02f);
    }

    [Fact]
    public void SymmetryMirror2_DeadCenterCollapsesIntoSinglePiece()
    {
        var results = new List<FactorySnapMath.SymmetryPlacement>();
        FactorySnapMath.ComputeSymmetryDeduplicated(
            pos: new Vector3(0.02f, 1.0f, 0f),
            rot: Quaternion.Identity,
            partSize: Vector3.One,
            symmetryCount: 2,
            isMirror2: true,
            symOrigin: Vector3.Zero,
            radialAxis: Vector3.UnitZ,
            output: results);

        Assert.Single(results);
        Assert.Equal(0f, results[0].Position.X);
        Assert.False(results[0].Mirrored);

        // Off-center still yields 2 mirrored pieces
        FactorySnapMath.ComputeSymmetryDeduplicated(
            pos: new Vector3(1.5f, 1.0f, 0f),
            rot: Quaternion.Identity,
            partSize: Vector3.One,
            symmetryCount: 2,
            isMirror2: true,
            symOrigin: Vector3.Zero,
            radialAxis: Vector3.UnitZ,
            output: results);

        Assert.Equal(2, results.Count);
        Assert.InRange(results[1].Position.X, -1.501f, -1.499f);
        Assert.True(results[1].Mirrored);
    }

    [Fact]
    public void SymmetryRadial4_DeadCenterCollapsesOnBothZAndYAxes()
    {
        var results = new List<FactorySnapMath.SymmetryPlacement>();

        // Dead-center on Z-axis (ship/aircraft fuselage)
        FactorySnapMath.ComputeSymmetryDeduplicated(
            pos: new Vector3(0.01f, 1.01f, 2.5f),
            rot: Quaternion.Identity,
            partSize: Vector3.One,
            symmetryCount: 4,
            isMirror2: false,
            symOrigin: new Vector3(0f, 1.0f, 0f),
            radialAxis: Vector3.UnitZ,
            output: results);

        Assert.Single(results);
        Assert.InRange(results[0].Position.X, -0.001f, 0.001f);
        Assert.InRange(results[0].Position.Y, 0.999f, 1.001f);
        Assert.InRange(results[0].Position.Z, 2.499f, 2.501f);

        // Dead-center on Y-axis (station/tower vertical axis)
        FactorySnapMath.ComputeSymmetryDeduplicated(
            pos: new Vector3(0.02f, 3.0f, -0.01f),
            rot: Quaternion.Identity,
            partSize: Vector3.One,
            symmetryCount: 4,
            isMirror2: false,
            symOrigin: Vector3.Zero,
            radialAxis: Vector3.UnitY,
            output: results);

        Assert.Single(results);
        Assert.InRange(results[0].Position.X, -0.001f, 0.001f);
        Assert.InRange(results[0].Position.Y, 2.999f, 3.001f);
        Assert.InRange(results[0].Position.Z, -0.001f, 0.001f);

        // Off-axis yields 4 distinct copies
        FactorySnapMath.ComputeSymmetryDeduplicated(
            pos: new Vector3(2.0f, 3.0f, 0f),
            rot: Quaternion.Identity,
            partSize: Vector3.One,
            symmetryCount: 4,
            isMirror2: false,
            symOrigin: Vector3.Zero,
            radialAxis: Vector3.UnitY,
            output: results);

        Assert.Equal(4, results.Count);
    }

    [Fact]
    public void GridNodeSnap_MountsFlushAndStaysUpright()
    {
        var parentNodes = FactorySnapMath.GenerateDefaultNodes(Vector3.One);
        var childNodes = FactorySnapMath.GenerateDefaultNodes(Vector3.One);
        var rightFace = parentNodes.First(n => n.Name == "right");

        FactorySnapMath.ComputeNodeSnapTransform(
            parentPos: new Vector3(0f, 0.5f, 0f),
            parentRot: Quaternion.Identity,
            parentSocket: rightFace,
            childSockets: childNodes,
            userRotOffset: Quaternion.Identity,
            isGridPiece: true,
            out Vector3 childPos,
            out Quaternion childRot,
            out Vector3 snapPos,
            out Vector3 snapNorm);

        Assert.InRange(childPos.X, 0.999f, 1.001f);
        Assert.InRange(childPos.Y, 0.499f, 0.501f);
        Assert.InRange(childPos.Z, -0.001f, 0.001f);
        Assert.True(Quaternion.Dot(childRot, Quaternion.Identity) > 0.999f);
        Assert.InRange(snapPos.X, 0.499f, 0.501f);
        Assert.InRange(snapNorm.X, 0.999f, 1.001f);
    }

    [Fact]
    public void MapDependencyGuard_BlocksChainsCyclesAndCraftNesting()
    {
        var leafCraft = new MapDocument();
        leafCraft.Add("CraftHullShermanWelded");

        var nestedCraft = new MapDocument();
        var badStamp = nestedCraft.Add("LevelStamp");
        badStamp.Components.Add(new Dictionary<string, object> { ["type"] = "LevelStamp", ["level"] = "Shuttle" });

        var middleMap = new MapDocument();
        var midSpace = middleMap.Add("MapSpace");
        midSpace.Components.Add(new Dictionary<string, object> { ["type"] = "MapSpace", ["map"] = "Shuttle" });

        // 1. Leaf craft is valid; nested craft with LevelStamp is rejected.
        Assert.True(MapDependencyGuard.ValidateCraft("MyFighter", leafCraft, null, out _));
        Assert.False(MapDependencyGuard.ValidateCraft("BadCraft", nestedCraft, null, out string craftErr));
        Assert.Contains("Shuttle", craftErr);

        // 2. Root playable map -> leaf craft (depth 1) is allowed.
        Assert.True(MapDependencyGuard.ValidateEmbed(["Dock"], "Shuttle", leafCraft, null, out _));

        // 3. Self-reference cycle (Dock -> Dock) is blocked.
        Assert.False(MapDependencyGuard.ValidateEmbed(["Dock"], "Dock", leafCraft, null, out string selfErr));
        Assert.Contains("Cyclic", selfErr);

        // 4. Chained dependency (World -> MiddleMap -> Shuttle) is blocked!
        Assert.False(MapDependencyGuard.ValidateEmbed(["World"], "MiddleMap", middleMap, null, out string chainErr));
        Assert.Contains("Chained", chainErr);
    }

    [Fact]
    public void VehicleMaps_AreInCraftFilesAndExcludedFromPlayableMapList()
    {
        var playableIds = MapFiles.List().Select(m => m.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var craftIds = CraftFiles.List().Select(c => c.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var levelIds = MapFiles.ListLevels().Select(m => m.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);

        // Singleplayer only lists solar system world maps (Sky, Solar) — no ships, stations, docks, or arenas!
        Assert.Contains("Sky", playableIds);
        Assert.Contains("Solar", playableIds);
        Assert.DoesNotContain("Shuttle", playableIds);
        Assert.DoesNotContain("Plane", playableIds);
        Assert.DoesNotContain("ParkourBarge", playableIds);
        Assert.DoesNotContain("Dock", playableIds);
        Assert.DoesNotContain("Hold", playableIds);
        Assert.DoesNotContain("Ring", playableIds);
        Assert.DoesNotContain("Station", playableIds);
        Assert.DoesNotContain("Arena", playableIds);

        Assert.Contains("Shuttle", craftIds);
        Assert.Contains("Plane", craftIds);
        Assert.Contains("ParkourBarge", craftIds);
        Assert.Contains("Dock", craftIds);
        Assert.Contains("Hold", craftIds);
        Assert.Contains("Ring", craftIds);
        Assert.Contains("Station", craftIds);

        // Level modules remain stampable via MapFiles.ListLevels()
        Assert.Contains("Arena", levelIds);
        Assert.Contains("Parkour", levelIds);

        // MapFiles.Resolve still resolves modules & crafts for MapSpace/LevelStamp without listing them in SinglePlayer!
        Assert.NotNull(MapFiles.Resolve("Shuttle"));
        Assert.NotNull(MapFiles.Resolve("Arena"));
        Assert.Null(MapFiles.ResolvePlayable("Shuttle"));

        // MapFiles.ListStampables exposes modules AND orbital/surface crafts (Station, Ring, Dock) to the Map Editor & F7 Levels tab.
        var stampableIds = MapFiles.ListStampables().Select(m => m.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Assert.Contains("Arena", stampableIds);
        Assert.Contains("Station", stampableIds);
        Assert.Contains("Ring", stampableIds);
        Assert.Contains("Dock", stampableIds);
    }

    [Fact]
    public void SpawnPointComponent_SupportsPlanetaryCoordinatesRoundTrip()
    {
        var doc = new MapDocument();
        var ent = doc.Add("PlayerSpawn");
        ent.SetOverride("SpawnPoint", "on", "Home");
        ent.SetOverride("SpawnPoint", "latitude", "12.5");
        ent.SetOverride("SpawnPoint", "longitude", "-45.25");
        ent.SetOverride("SpawnPoint", "height", "2.5");
        ent.SetOverride("SpawnPoint", "heading", "90");

        string yaml = MapSerializer.Write(doc);
        var parsed = MapSerializer.Parse(yaml);
        var found = parsed.Find(ent.Uid);
        Assert.NotNull(found);
        Assert.Equal("Home", found!.GetOverride("SpawnPoint", "on"));
        Assert.Equal("12.5", found.GetOverride("SpawnPoint", "latitude"));
        Assert.Equal("-45.25", found.GetOverride("SpawnPoint", "longitude"));
        Assert.Equal("2.5", found.GetOverride("SpawnPoint", "height"));
        Assert.Equal("90", found.GetOverride("SpawnPoint", "heading"));
    }

    [Fact]
    public void ForceDrivenRoll_AcceleratesDownhillDeceleratesUphillAndCouplesSpinToVelocity()
    {
        var up = Vector3.UnitY;
        var fwd = Vector3.UnitZ;
        var right = Vector3.UnitX;

        // 1. Downhill slope (+Z tilted down 25 deg): normal tilts toward +Z
        float slopeRad = 25f * (MathF.PI / 180f);
        var downhillNormal = Vector3.Normalize(new Vector3(0f, MathF.Cos(slopeRad), MathF.Sin(slopeRad)));
        var uphillNormal = Vector3.Normalize(new Vector3(0f, MathF.Cos(slopeRad), -MathF.Sin(slopeRad)));

        var down = new Asswipe.Shared.Components.Movement.CombatMovementComponent();
        Asswipe.Shared.Movement.MovementManeuvers.StartRoll(ref down, fwd, 4.0f, fwd, right, fromCrouch: false);
        down.RollStyle = Asswipe.Shared.Components.Movement.RollStyle.Tucked;
        Vector3 downVel = fwd * down.RollSpeed;

        var upMove = new Asswipe.Shared.Components.Movement.CombatMovementComponent();
        Asswipe.Shared.Movement.MovementManeuvers.StartRoll(ref upMove, fwd, 4.0f, fwd, right, fromCrouch: false);
        upMove.RollStyle = Asswipe.Shared.Components.Movement.RollStyle.Tucked;
        Vector3 upVel = fwd * upMove.RollSpeed;

        var intent = new Asswipe.Shared.Components.Movement.MovementIntent { Roll = true };
        const float dt = 1f / 60f;
        for (int i = 0; i < 15; i++)
        {
            var sDown = Asswipe.Shared.Movement.MovementManeuvers.ApplyRollForces(ref down, intent, up, downhillNormal, Vector3.Zero, Vector3.Zero, dt, ref downVel);
            Asswipe.Shared.Movement.MovementManeuvers.AdvanceRollFromVelocity(ref down, downVel, sDown, fwd, right, dt);

            var sUp = Asswipe.Shared.Movement.MovementManeuvers.ApplyRollForces(ref upMove, intent, up, uphillNormal, Vector3.Zero, Vector3.Zero, dt, ref upVel);
            Asswipe.Shared.Movement.MovementManeuvers.AdvanceRollFromVelocity(ref upMove, upVel, sUp, fwd, right, dt);
        }

        // Downhill accelerates & spins further; uphill decelerates & spins less!
        Assert.True(downVel.Length() > 4.5f, $"Expected downhill acceleration, got {downVel.Length():0.00} m/s");
        Assert.True(upVel.Length() < 3.0f, $"Expected uphill deceleration, got {upVel.Length():0.00} m/s");
        Assert.True(down.RollAngle > upMove.RollAngle + 30f, $"Downhill spin ({down.RollAngle:0.0} deg) must outpace uphill ({upMove.RollAngle:0.0} deg)");

        // 2. External sideways wind/impulse deflects roll velocity AND updates RollHeading to match!
        var side = new Asswipe.Shared.Components.Movement.CombatMovementComponent();
        Asswipe.Shared.Movement.MovementManeuvers.StartRoll(ref side, fwd, 3.5f, fwd, right, fromCrouch: false);
        side.RollStyle = Asswipe.Shared.Components.Movement.RollStyle.Tucked;
        Vector3 sideVel = fwd * side.RollSpeed;
        var sSide = Asswipe.Shared.Movement.MovementManeuvers.ApplyRollForces(ref side, intent, up, up, Vector3.Zero, new Vector3(-25f, 0f, 0f), 0.2f, ref sideVel);
        Asswipe.Shared.Movement.MovementManeuvers.AdvanceRollFromVelocity(ref side, sideVel, sSide, fwd, right, 0.2f);
        Assert.True(sideVel.X < -3.0f, "Side external force should deflect roll velocity");
        Assert.True(side.RollHeading > 0.35f, $"RollHeading should steer to follow live deflected velocity (got {side.RollHeading:0.00} rad)");
    }

    [Fact]
    public void ScaledAndMirroredNodeSnap_MatesSocketsFlushWithoutOffsetDrift()
    {
        // Parent is an off-center mesh (bottom-origin cockpit) scaled non-uniformly by (2.0, 0.5, 1.5).
        Vector3 parentLocalCenter = new(0f, 0.45f, 0.10f);
        Vector3 parentSize = new(1.2f, 0.9f, 2.0f);
        Vector3 parentScale = new(2.0f, 0.5f, 1.5f);
        var parentRawNodes = FactorySnapMath.GenerateDefaultNodes(parentLocalCenter, parentSize);
        var parentRight = FactorySnapMath.TransformSocket(parentRawNodes.First(n => n.Name == "right"), parentScale, mirrorX: false);

        // Child is a wing scaled by (1.5, 2.0, 0.8) and mirrored across X!
        Vector3 childLocalCenter = new(0.25f, 0.05f, 0f);
        Vector3 childSize = new(3.0f, 0.2f, 1.8f);
        Vector3 childScale = new(1.5f, 2.0f, 0.8f);
        var childRawNodes = FactorySnapMath.GenerateDefaultNodes(childLocalCenter, childSize, isWing: true);
        var childScaledNodes = FactorySnapMath.TransformSockets(childRawNodes, childScale, mirrorX: true);

        Vector3 parentPos = new(1.0f, 2.0f, -0.5f);
        Quaternion parentRot = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.4f);

        FactorySnapMath.ComputeNodeSnapTransform(
            parentPos, parentRot, parentRight, childScaledNodes,
            userRotOffset: Quaternion.Identity,
            isGridPiece: false,
            out Vector3 childPos, out Quaternion childRot, out Vector3 snapPos, out _);

        // Verify the parent's scaled right socket and the child's mated scaled+mirrored socket meet at the exact same world point!
        Vector3 expectedParentSocketW = parentPos + Vector3.Transform(parentRight.LocalPosition, parentRot);
        Assert.True(Vector3.Distance(expectedParentSocketW, snapPos) < 1e-4f);

        // Find the child socket closest to snapPos — it must match flush (< 1e-3 m)!
        float minErr = childScaledNodes
            .Select(cn => Vector3.Distance(childPos + Vector3.Transform(cn.LocalPosition, childRot), snapPos))
            .Min();
        Assert.True(minErr < 1e-3f, $"Scaled+mirrored child socket missed parent snap point by {minErr:0.0000} m");
    }

    [Fact]
    public void FactionWeapons_AllCycleMultipleShotsAndHaveArticulatedDetachableMagazines()
    {
        using var core = new Core(server: true);
        var proto = IoCManager.Resolve<PrototypeManager>();
        proto.LoadPrototypesFromDirectory(Path.Combine(AppContext.BaseDirectory, "Assets", "Prototypes"));

        string[] ids = ["BlueHeavyRifle", "RedBeltMG", "PurpleLaserCarbine", "PurplePlasmaLauncher"];
        foreach (string id in ids)
        {
            var def = proto.TryIndex<WeaponDefinitionPrototype>(id);
            Assert.NotNull(def);
            Assert.False(string.IsNullOrWhiteSpace(def!.Skeleton), $"{id} must use an articulated skeleton so magazines detach and internals animate.");
            Assert.NotNull(def.Mechanism);
            Assert.True(def.Mechanism!.IndexOf(def.Mechanism.Magazine) >= 0, $"{id} must have a detachable Magazine part.");
            Assert.Contains(def.Mechanism.Links, l => l.Kind == MechanismLinkKind.Eject);
            Assert.Contains(def.Mechanism.Links, l => l.Kind == MechanismLinkKind.Feed);

            // Simulate pulling and releasing the trigger 5 times — every faction weapon must fire 5 consecutive shots!
            var sim = new WeaponActionSimulator();
            sim.Reset(def);
            var events = new List<MechanismEvent>();
            for (int shot = 0; shot < 5; shot++)
            {
                // Pull trigger until shot fires and bolt cycles
                for (int step = 0; step < 30; step++)
                    MechanismSimulation.Run(def.Mechanism, ref sim.Firearm, new MechanismHand { Finger = true, Part = -1 }, 0.01f, events);
                // Release trigger to reset semi-auto disconnector
                for (int step = 0; step < 20; step++)
                    MechanismSimulation.Run(def.Mechanism, ref sim.Firearm, new MechanismHand { Finger = false, Part = -1 }, 0.01f, events);
            }

            Assert.True(sim.Firearm.ShotsFired >= 5, $"{id} only fired {sim.Firearm.ShotsFired} shot(s) out of 5 (jam={sim.Firearm.Jam}, chamber={sim.Firearm.Chamber})!");
        }
    }

    [Fact]
    public void Pickpocket_AutoSucceedsWithoutRollingWhenTargetIsInPainOrUnconscious()
    {
        using var core = new Core(server: true);
        var thief = core.World.Create();
        var victim = core.World.Create(new NerveComponent { PainLeft = 5f });
        var rng = new SharedRandom(12345u);
        var rngCopy = rng;

        // In pain -> auto-succeeds without consuming RNG state
        Assert.False(ItemContests.CanNoticePickpocket(victim));
        Assert.True(ItemContests.Pickpocket(ref rng, thief, victim, inActiveHand: true, out int t1, out int o1));
        Assert.Equal(0, t1);
        Assert.Equal(0, o1);
        Assert.Equal(rngCopy, rng);

        // Unconscious -> auto-succeeds without rolling
        core.World.Get<NerveComponent>(victim) = new NerveComponent { UnconsciousLeft = 10f };
        Assert.False(ItemContests.CanNoticePickpocket(victim));
        Assert.True(ItemContests.Pickpocket(ref rng, thief, victim, inActiveHand: true, out _, out _));

        // Healthy & awake -> can notice (rolls normally)
        core.World.Get<NerveComponent>(victim) = new NerveComponent();
        Assert.True(ItemContests.CanNoticePickpocket(victim));

        // Dead -> auto-succeeds without rolling
        core.World.Add<DeadComponent>(victim);
        Assert.False(ItemContests.CanNoticePickpocket(victim));
    }

    [Fact]
    public void ScrambleAnatomy_RejectsCrossedLimbsAndClampsSidewaysLead()
    {
        var torso = new Vector3D<double>(0.0, 1.0, 0.0);
        var up = Vector3.UnitY;
        var into = Vector3.UnitZ;
        var right = Vector3.Cross(into, up); // -X is character right, +X is character left

        var state = new ScrambleStateComponent
        {
            HandR = new ScrambleHold { Valid = true, WorldPoint = torso + (up * 0.35f + right * 0.28f).ToDouble() },
            FootL = new ScrambleHold { Valid = true, WorldPoint = torso + (-up * 0.44f - right * 0.22f).ToDouble() },
            FootR = new ScrambleHold { Valid = true, WorldPoint = torso + (-up * 0.44f + right * 0.22f).ToDouble() },
        };

        // Valid left hand hold: left of centerline, left of HandR, above FootL, in front of torso
        var goodLeft = torso + (up * 0.36f - right * 0.26f + into * 0.35f).ToDouble();
        Assert.True(ScrambleMovementSystem.IsValidLimbHold(0, goodLeft, torso, up, into, right, in state));

        // Crossed left hand hold (on right side of chest) -> REJECTED
        var crossedLeft = torso + (up * 0.36f + right * 0.12f + into * 0.35f).ToDouble();
        Assert.False(ScrambleMovementSystem.IsValidLimbHold(0, crossedLeft, torso, up, into, right, in state));

        // Left hand behind the climber's back -> REJECTED
        var behindBack = torso + (up * 0.36f - right * 0.26f - into * 0.30f).ToDouble();
        Assert.False(ScrambleMovementSystem.IsValidLimbHold(0, behindBack, torso, up, into, right, in state));

        // Left hand below left foot -> REJECTED
        var belowFoot = torso + (-up * 0.55f - right * 0.26f + into * 0.35f).ToDouble();
        Assert.False(ScrambleMovementSystem.IsValidLimbHold(0, belowFoot, torso, up, into, right, in state));

        // Moving strongly right must STILL keep HandL's ideal socket strictly on the left side of centerline!
        var idealL = ScrambleMovementSystem.ComputeIdealSocket(0, torso, up, right, right * 2.0f);
        float latL = Vector3.Dot((idealL - torso).ToFloat(), right);
        Assert.True(latL <= -0.13f, $"HandL ideal socket drifted across centerline to lat={latL:F3}");

        // Moving strongly left must STILL keep HandR's ideal socket strictly on the right side of centerline!
        var idealR = ScrambleMovementSystem.ComputeIdealSocket(1, torso, up, right, -right * 2.0f);
        float latR = Vector3.Dot((idealR - torso).ToFloat(), right);
        Assert.True(latR >= 0.13f, $"HandR ideal socket drifted across centerline to lat={latR:F3}");
    }

    [Fact]
    public void JoystickOverride_ClaimsMovementKeysAndDrivesAllThreeAxes()
    {
        using var core = new Core(server: true);
        var machine = core.World.Create(new MachineComponent());
        var stick = core.World.Create(new MachineControlComponent
        {
            Id = "stick",
            Kind = ControlKind.Joystick,
            Machine = machine,
            Min = -30f, Max = 30f, Rest = 0f,
            RollMin = -30f, RollMax = 30f,
            TwistMin = -35f, TwistMax = 35f,
            Grabbed = true
        });
        var throttle = core.World.Create(new MachineControlComponent
        {
            Id = "ahead",
            Kind = ControlKind.Lever,
            Machine = machine,
            Min = -28f, Max = 28f, Rest = 0f, Value = 0f
        });
        var pilot = core.World.Create(new MachineOperatorComponent
        {
            Machine = machine,
            Grab = stick,
            SideUp = true,
            AheadUp = true
        });

        Assert.Equal(stick, MachineKeys.Joystick(in core.World.Get<MachineOperatorComponent>(pilot)));
        Assert.True(MachineKeys.OverridesMovement(in core.World.Get<MachineOperatorComponent>(pilot)));

        // Pressing W/S or A/D while holding the Shuttle joystick must NOT kick the pilot off the helm!
        Assert.False(MachineKeys.Leaves(core.World, pilot, new Vector2(1f, 0f)));
        Assert.False(MachineKeys.Leaves(core.World, pilot, new Vector2(0f, 1f)));
        Assert.False(MachineKeys.Leaves(core.World, pilot, new Vector2(-1f, -1f)));

        // Drive pitch, roll, and yaw via keyboard override
        ref var sc = ref core.World.Get<MachineControlComponent>(stick);
        MachineKeys.StepJoystickOverride(ref sc, pitchAxis: 1f, rollAxis: -1f, yawAxis: 1f, dt: 0.5f);
        Assert.InRange(sc.Target, 29f, 30f);
        Assert.InRange(sc.RollTarget, -30f, -29f);
        Assert.InRange(sc.TwistTarget, 34f, 35f);

        // Releasing keys re-centers all 3 joystick axes cleanly to rest
        MachineKeys.StepJoystickOverride(ref sc, pitchAxis: 0f, rollAxis: 0f, yawAxis: 0f, dt: 0.5f);
        Assert.Equal(0f, sc.Target);
        Assert.Equal(0f, sc.RollTarget);
        Assert.Equal(0f, sc.TwistTarget);

        // Throttle lever advances incrementally and holds position
        ref var tc = ref core.World.Get<MachineControlComponent>(throttle);
        MachineKeys.StepThrottleLever(ref tc, axis: 1f, dt: 0.25f);
        Assert.True(tc.Target > 10f && tc.Grabbed);
    }

    [Fact]
    public void ItemFactory_SpawnsFullFactionWeaponItemsWithCloseLookAndItemComponents()
    {
        using var core = new Core(server: true);
        var proto = IoCManager.Resolve<PrototypeManager>();
        proto.LoadPrototypesFromDirectory(Path.Combine(AppContext.BaseDirectory, "Assets", "Prototypes"));

        foreach (string id in new[] { "BlueHeavyRifle", "RedBeltMG", "PurpleLaserCarbine", "PurplePlasmaLauncher", "M16" })
        {
            var weapon = proto.TryIndex<CombatWeaponPrototype>(id);
            Assert.NotNull(weapon);
            var spawned = ItemFactory.SpawnWeapon(proto, core.World, weapon!, 0);
            Assert.True(core.World.Has<WeaponItemComponent>(spawned), $"{id} missing WeaponItemComponent");
            Assert.True(core.World.Has<ItemComponent>(spawned), $"{id} missing ItemComponent");
            Assert.True(core.World.Has<CloseLookComponent>(spawned), $"{id} missing CloseLookComponent");
        }
    }
}
