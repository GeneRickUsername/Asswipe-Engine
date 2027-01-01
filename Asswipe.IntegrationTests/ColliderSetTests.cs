using Silk.NET.Maths;
using System.Numerics;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Physics;
using Asswipe.Shared.Prototypes.Physics;
using Asswipe.Systems.Physics;
using BepuPhysics;
using BepuPhysics.Collidables;
using BepuPhysics.Trees;
using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>
/// Several collision shapes per entity: a collider set builds into one Bepu compound on a single static or body. These run
/// the real physics system headless (no window), plus the YAML round trip and the unchanged single-shape path.
/// </summary>
[Trait("Category", "Integration")]
[Collection("Game")]
public sealed class ColliderSetTests
{
    private struct Closest : IRayHitHandler
    {
        public float T; public bool Hit; public int Child;
        public bool AllowTest(CollidableReference c) => true;
        public bool AllowTest(CollidableReference c, int childIndex) => true;
        public void OnRayHit(in RayData ray, ref float maximumT, float t, in Vector3 normal, CollidableReference c, int childIndex)
        {
            if (t >= maximumT) return;
            maximumT = t; T = t; Hit = true; Child = childIndex;
        }
    }

    private static (Core core, BepuPhysicsSystem bepu) Create()
    {
        var core = new Core();
        // Nothing pulls by itself. This is 1 g straight down everywhere.
        core.PhysicsContext.GravityCallbacks.Field.Set([new Asswipe.Shared.Data.Gravity.GravityPlanet(new(0, -1e12, 0), 1f, double.PositiveInfinity, 0)], []);
        // Only its physics is needed, not the systems it works with in the game.
        Asswipe.Engine.InjectionContext.SuppressAutoInject = true;
        var bepu = new BepuPhysicsSystem { Core = core };
        Asswipe.Engine.InjectionContext.SuppressAutoInject = false;
        typeof(BepuPhysicsSystem).GetField("_physics", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .SetValue(bepu, core.PhysicsContext);
        return (core, bepu);
    }

    private static BoneColliderDefinition MakeBox(Vector3 offset, Vector3 size, float mass = 0.5f) =>
        new() { Shape = ColliderShapeKind.Box, Size = size, Offset = offset, MassFraction = mass };

    private static Closest Cast(BepuPhysicsSystem bepu, Vector3 origin, Vector3 dir)
    {
        var handler = new Closest();
        bepu.Simulation.RayCast(origin, dir, 100f, ref handler);
        return handler;
    }

    [Fact]
    public void StaticCompoundIsHitOnEachShapeAndNotBetween()
    {
        var (_, bepu) = Create();
        var set = new ColliderSetPrototype
        {
            ID = "Test",
            Colliders = { MakeBox(new Vector3(-2, 0, 0), Vector3.One), MakeBox(new Vector3(2, 0, 0), Vector3.One), MakeBox(new Vector3(0, 3, 0), Vector3.One) }
        };
        bepu.AddStaticCollider(set, new Vector3D<double>(100, 0, 0), Quaternion.Identity, Vector3.One);
        bepu.Simulation.Statics.Count.ToString(); // static exists
        bepu.Simulation.Timestep(1f / 60f);

        Assert.True(Cast(bepu, new Vector3(98, 10, 0), -Vector3.UnitY).Hit);   // left shape
        Assert.True(Cast(bepu, new Vector3(102, 10, 0), -Vector3.UnitY).Hit);  // right shape
        Assert.True(Cast(bepu, new Vector3(100, 10, 0), -Vector3.UnitY).Hit);  // the raised one in the middle
        Assert.False(Cast(bepu, new Vector3(100, 1.5f, 0), -Vector3.UnitY).Hit); // gap under the raised shape, between the others
        Assert.False(Cast(bepu, new Vector3(95, 10, 0), -Vector3.UnitY).Hit);  // beside everything
    }

    [Fact]
    public void RotatedAndPlacedShapesFollowTheEntityPose()
    {
        var (_, bepu) = Create();
        var set = new ColliderSetPrototype { ID = "Test", Colliders = { MakeBox(new Vector3(2, 0, 0), new Vector3(1, 1, 1)), MakeBox(new Vector3(0, 0, 0), new Vector3(1, 1, 1)) } };
        // Entity turned 90 degrees about Y: the +X shape ends up on -Z.
        bepu.AddStaticCollider(set, Vector3D<double>.Zero, Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2f), Vector3.One);
        Assert.True(Cast(bepu, new Vector3(0, 5, -2), -Vector3.UnitY).Hit);
        Assert.False(Cast(bepu, new Vector3(2, 5, 0), -Vector3.UnitY).Hit);
    }

    [Fact]
    public void EntityScaleScalesOffsetsAndSizes()
    {
        var (_, bepu) = Create();
        var set = new ColliderSetPrototype { ID = "Test", Colliders = { MakeBox(new Vector3(1, 0, 0), Vector3.One), MakeBox(new Vector3(-1, 0, 0), Vector3.One) } };
        bepu.AddStaticCollider(set, Vector3D<double>.Zero, Quaternion.Identity, new Vector3(3, 1, 1));
        Assert.True(Cast(bepu, new Vector3(3, 5, 0), -Vector3.UnitY).Hit);   // offset 1 * scale 3
        Assert.False(Cast(bepu, new Vector3(1, 5, 0), -Vector3.UnitY).Hit);  // x=1 lies in the gap between the two widened shapes
    }

    [Fact]
    public void SingleCentredShapeStaysAPlainShape()
    {
        var (_, bepu) = Create();
        var one = bepu.BuildCompound(new[] { MakeBox(Vector3.Zero, new Vector3(2, 1, 1)) }, 5f, Vector3.One, dynamic: true);
        Assert.False(one.IsCompound);
        Assert.Equal(Vector3.Zero, one.Center);
        Assert.Equal(Box.Id, one.Shape.Type);

        var offset = bepu.BuildCompound(new[] { MakeBox(new Vector3(0, 1, 0), Vector3.One) }, 5f, Vector3.One, dynamic: true);
        Assert.True(offset.IsCompound);

        var many = bepu.BuildCompound(Enumerable.Range(0, 12).Select(i => MakeBox(new Vector3(i, 0, 0), Vector3.One)).ToList(), 5f, Vector3.One, dynamic: false);
        Assert.Equal(BigCompound.Id, many.Shape.Type);
    }

    [Fact]
    public void DynamicCompoundFallsAndRestsOnItsLowestShape()
    {
        var (_, bepu) = Create();
        bepu.AddStaticBox(new Vector3D<double>(0, -0.5, 0), new Vector3(50, 1, 50));
        // A dumbbell: two balls 2 m apart. Its centre of mass is the entity origin.
        var set = new ColliderSetPrototype
        {
            ID = "Dumbbell",
            Mass = 4f,
            Colliders =
            {
                new BoneColliderDefinition { Shape = ColliderShapeKind.Sphere, Radius = 0.5f, Offset = new Vector3(-1, 0, 0) },
                new BoneColliderDefinition { Shape = ColliderShapeKind.Sphere, Radius = 0.5f, Offset = new Vector3(1, 0, 0) },
            }
        };
        var handle = bepu.AddCompoundBody(set, new WorldPose(new Vector3D<double>(0, 3, 0), Quaternion.Identity), Vector3.One, kinematic: false, 0.05f, out var com);
        Assert.True(com.Length() < 1e-4f);
        for (int i = 0; i < 240; i++) bepu.Simulation.Timestep(1f / 60f);
        var pose = bepu.Simulation.Bodies[handle].Pose;
        Assert.InRange(pose.Position.Y, 0.35f, 0.65f); // resting on the balls, not through the floor or on its origin
    }

    [Fact]
    public void ColliderSetYamlRoundTrips()
    {
        var set = new ColliderSetPrototype
        {
            ID = "Crate",
            Mass = 20f,
            Friction = 0.5f,
            Colliders =
            {
                new BoneColliderDefinition { Shape = ColliderShapeKind.Box, Size = new Vector3(1, 2, 3), Offset = new Vector3(0.5f, 0, 0), Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.5f), Scale = new Vector3(1, 2, 1) },
                new BoneColliderDefinition { Shape = ColliderShapeKind.Capsule, Radius = 0.2f, Length = 0.7f },
            }
        };
        string dir = Path.Combine(Path.GetTempPath(), "colliderset-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "Crate.yml"), ColliderSetAuthoring.ToYaml(set));
            var core = new Core();
            core.PrototypeManager.LoadPrototypesFromDirectory(dir);
            var loaded = core.PrototypeManager.TryIndex<ColliderSetPrototype>("Crate");
            Assert.NotNull(loaded);
            Assert.Equal(20f, loaded.Mass);
            Assert.Equal(2, loaded.Colliders.Count);
            Assert.Equal(new Vector3(1, 2, 3), loaded.Colliders[0].Size);
            Assert.Equal(new Vector3(1, 2, 1), loaded.Colliders[0].Scale);
            Assert.Equal(ColliderShapeKind.Capsule, loaded.Colliders[1].Shape);
            Assert.True(Quaternion.Dot(set.Colliders[0].Rotation, loaded.Colliders[0].Rotation) > 0.9999f);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void ExistingSingleColliderDataStillLoads()
    {
        // The shipped skeleton ragdoll profiles (the old one-collider-per-bone data) and the plain rigid body shapes are untouched.
        var core = new Core();
        core.PrototypeManager.LoadPrototypesFromDirectory(Path.Combine(ScenarioRun.RepositoryRoot(), "Assets", "Prototypes", "Ragdolls"));
        var profile = core.PrototypeManager.TryIndex<RagdollProfilePrototype>("PlayerRagdoll");
        Assert.NotNull(profile);
        Assert.NotEmpty(profile.Bodies);

        Assert.Equal(0, (int)Asswipe.Shared.Components.RigidBodyShapeKind.Box);
        Assert.Equal(3, (int)Asswipe.Shared.Components.RigidBodyShapeKind.Capsule);

        // A single legacy shape wrapped as a set builds the same plain shape a single-shape RigidBody makes.
        var (_, bepu) = Create();
        var wrapped = ColliderSetAuthoring.FromSingle("Old", MakeBox(Vector3.Zero, new Vector3(1, 1, 1)));
        Assert.False(bepu.BuildCompound(wrapped.Colliders, wrapped.Mass, Vector3.One, dynamic: false).IsCompound);
    }

    [Fact]
    public void GizmoPoseRoundTripsThroughTheEntityFrame()
    {
        // An entity turned and moved: the editor hands the gizmo a world pose and stores the shape in the entity frame.
        var entityRot = Quaternion.Normalize(Quaternion.CreateFromYawPitchRoll(0.7f, 0.3f, -0.2f));
        var entityWorld = Silk.NET.Maths.Matrix4X4.CreateFromQuaternion(new Silk.NET.Maths.Quaternion<double>(entityRot.X, entityRot.Y, entityRot.Z, entityRot.W))
                          * Silk.NET.Maths.Matrix4X4.CreateTranslation(new Silk.NET.Maths.Vector3D<double>(5000, 20, -300));
        var def = new BoneColliderDefinition();
        var worldPos = new Silk.NET.Maths.Vector3D<double>(5001.5, 21, -299);
        var worldRot = Quaternion.Normalize(Quaternion.CreateFromYawPitchRoll(-1.1f, 0.4f, 0.9f));

        Asswipe.Client.Systems.Editor.ColliderEditorSystem.ApplyGizmo(def, entityWorld, worldPos, worldRot, new Vector3(1, 2, 3));
        var back = BoneColliderMath.GetWorldPose(entityWorld, def);

        Assert.True((back.Center - worldPos).Length < 1e-3);
        Assert.True(MathF.Abs(Quaternion.Dot(back.Rotation, worldRot)) > 0.99999f);
        Assert.Equal(new Vector3(1, 2, 3), def.Scale);
    }
}
