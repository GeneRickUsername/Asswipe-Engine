using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Blocks;
using Asswipe.Shared.Components.Cars;
using Asswipe.Shared.Data.Blocks;
using Asswipe.Shared.Data.Gravity;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Building;
using Asswipe.Shared.Systems.Blocks;
using Asswipe.Shared.Systems.Furniture;
using Asswipe.Shared.Systems.Gravity;
using Asswipe.Shared.Systems.Space;
using Silk.NET.Maths;

namespace Asswipe.Shared.Systems.Cars;

/// <summary>
/// Gives harmed chairs and machines their integrity back, and bolts down those that came off. Which tools and materials do that is up to
/// the <see cref="BuildStepPrototype"/>s that mend; the work itself goes by <see cref="Building.BuildingSystem"/>.
/// </summary>
public sealed class MendSystem : EntitySystem
{
    [Dependency] private SpaceSystem _spaces = default!;
    [Dependency] private GravitySystem _gravity = default!;
    [Dependency] private CarTankSystem _tanks = default!;
    [Dependency] private ChairSystem _chairs = default!;

    private static readonly QueryDescription Bolted = new QueryDescription().WithAll<BoltedComponent, TransformComponent>().WithNone<ParentComponent>();
    /// <summary>Less than this isn't worth mending.</summary>
    private const float Least = 0.005f;
    /// <summary>How far (m) under something the block it stands on is looked for.</summary>
    private const float Under = 0.2f;

    public override ExecutionPhase Phase => ExecutionPhase.Main;

    public static float IntegrityOf(Entity thing) => thing.Has<BoltedComponent>() ? thing.Get<BoltedComponent>().Integrity : 1f;

    public static bool Helps(float integrity, BuildStepPrototype step) => integrity < step.MendsTo - Least;

    /// <summary>How whole something is after a step.</summary>
    public static float After(float integrity, BuildStepPrototype step) => MathF.Max(integrity, MathF.Min(integrity + step.Mends, step.MendsTo));

    /// <summary>Whether a step does something for a chair or machine. One that came off has to be bolted down first, once it lies still and nobody sits in it.</summary>
    public bool Fits(Entity thing, BuildStepPrototype step)
    {
        if (!thing.Has<BoltedComponent>() || thing.Has<TumblingComponent>() || !Helps(IntegrityOf(thing), step)) return false;
        return step.Bolts == CarFixtureSystem.TornOff(thing) && !(step.Bolts && _chairs.Sitter(thing) != Entity.Null);
    }

    public List<Entity> Harmed()
    {
        var harmed = new List<Entity>();
        Core.World.Query(in Bolted, (Entity e, ref BoltedComponent bolts) => { if (bolts.Integrity < 1f) harmed.Add(e); });
        return harmed;
    }

    /// <summary>How far along a line the box round something is, or null when it misses.</summary>
    public static float? Hit(Entity thing, Vector3D<double> origin, Vector3 dir)
    {
        var t = thing.Get<TransformComponent>();
        var (center, size) = CarFixtureSystem.BoxOf(thing);
        Vector3 from = BlockGridSystem.ToGrid(t, origin) - center, along = Vector3.Transform(dir, Quaternion.Conjugate(t.Rotation));
        float near = 0f, far = float.MaxValue;
        for (int i = 0; i < 3; i++)
        {
            float half = size[i] / 2f;
            if (MathF.Abs(along[i]) < 1e-6f)
            {
                if (MathF.Abs(from[i]) > half) return null;
                continue;
            }
            float a = (-half - from[i]) / along[i], b = (half - from[i]) / along[i];
            (near, far) = (MathF.Max(near, MathF.Min(a, b)), MathF.Min(far, MathF.Max(a, b)));
        }
        return near <= far ? near : null;
    }

    public void Mend(Entity thing, BuildStepPrototype step)
    {
        if (!Fits(thing, step)) return;
        ref var bolts = ref thing.Get<BoltedComponent>();
        float before = bolts.Integrity;
        bolts.Integrity = After(before, step);
        if (step.Bolts) PutBack(thing);
        else if (Stood(thing) is { } stood)
        {
            // The straighter, the more of the harm is gone.
            ref var t = ref thing.Get<TransformComponent>();
            t.Rotation = Quaternion.Normalize(Quaternion.Slerp(t.Rotation, stood.Rotation, (bolts.Integrity - before) / (1f - before)));
            t.WorldMatrix = t.LocalMatrix;
        }
        DirtyReliable<BoltedComponent>(thing);
        DirtyReliable<TransformComponent>(thing);
    }

    /// <summary>Where it stood while it was whole, if that is in the space it is in and near enough, and still there.</summary>
    private (Vector3D<double> Position, Quaternion Rotation)? Stood(Entity thing)
    {
        if (!thing.Has<MountedComponent>()) return null;
        var was = thing.Get<MountedComponent>();
        int slot = _spaces.SlotOf(thing);
        var (position, rotation) = (was.Position, was.Rotation);
        if (was.Grid != Entity.Null)
        {
            if (!SkeletonHierarchy.IsAlive(was.Grid) || !was.Grid.Has<BlockGridComponent>() || _spaces.SlotOf(was.Grid) != slot) return null;
            var on = was.Grid.Get<TransformComponent>();
            var blocks = was.Grid.Get<BlockGridComponent>().Grid;
            Vector3 down = Vector3.Transform(-Vector3.UnitY, was.Rotation) * Under;
            if (blocks[BlockCell.At(was.On + down)].IsEmpty && blocks[BlockCell.At(was.On - down)].IsEmpty) return null;
            (position, rotation) = (BlockGridSystem.ToWorld(on, was.On), Quaternion.Normalize(on.Rotation * was.Rotation));
        }
        else if (was.Slot != slot) return null;
        return (position - thing.Get<TransformComponent>().Position).Length <= _tanks.Rules.BoltsBack ? (position, rotation) : null;
    }

    /// <summary>Back to where it was, or else upright on the spot where it lies.</summary>
    private void PutBack(Entity thing)
    {
        ref var t = ref thing.Get<TransformComponent>();
        if (Stood(thing) is { } stood) (t.Position, t.Rotation) = stood;
        else
        {
            var (center, size) = CarFixtureSystem.BoxOf(thing);
            Vector3 up = _gravity.UpAt(t.Position), middle = Vector3.Transform(center, t.Rotation);
            // What its lowest corner lies on is the ground.
            Vector3 side = new(Vector3.Dot(Vector3.Transform(Vector3.UnitX, t.Rotation), up), Vector3.Dot(Vector3.Transform(Vector3.UnitY, t.Rotation), up), Vector3.Dot(Vector3.Transform(Vector3.UnitZ, t.Rotation), up));
            float low = Vector3.Dot(Vector3.Abs(side), size) / 2f;
            Vector3 front = Vector3.Transform(Vector3.UnitZ, t.Rotation);
            if (Upright.Level(front, up).Length() < 0.1f) front = Vector3.Transform(Vector3.UnitY, t.Rotation);
            var turned = Upright.Facing(up, front);
            t.Position += (middle - up * low - Vector3.Transform(center - Vector3.UnitY * size.Y / 2f, turned)).ToDouble();
            t.Rotation = turned;
            if (thing.Has<MountedComponent>()) RemoveComponent<MountedComponent>(thing);
        }
        ref var now = ref thing.Get<TransformComponent>();
        now.WorldMatrix = now.LocalMatrix;
    }
}
