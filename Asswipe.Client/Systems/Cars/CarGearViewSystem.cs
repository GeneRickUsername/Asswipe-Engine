using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Blocks;
using Asswipe.Shared.Components.Cars;
using Asswipe.Shared.Components.Space;
using Asswipe.Shared.Data.Blocks;
using Asswipe.Shared.Data.Cars;
using Asswipe.Shared.Data.Space;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Physics;
using Asswipe.Shared.Prototypes.Cars;
using Asswipe.Shared.Systems.Blocks;
using Asswipe.Shared.Systems.Cars;
using Asswipe.Shared.Systems.Space;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Cars;

/// <summary>
/// Draws the treads, legs and hover pads of cars: tracks run round as fast as their side goes, feet stay where they stand until they
/// step, and pads lean the way they push. A parked car keeps them as they were. Wheels are drawn by <see cref="CarWheelViewSystem"/>.
/// </summary>
public sealed class CarGearViewSystem : EntitySystem
{
    [Dependency] private SpaceSystem _spaces = default!;
    [Dependency] private CarTankSystem _tanks = default!;

    private static readonly QueryDescription Grids = new QueryDescription().WithAll<BlockGridComponent, TransformComponent>();
    private static readonly QueryDescription Cars = new QueryDescription().WithAll<CarComponent, ShipComponent, SpaceComponent>();

    /// <summary>Treads look for the ground from this far (m) over the middle of their block, and drop at most this fast (m/s).</summary>
    private const float Over = 0.4f, Drops = 3f;
    /// <summary>How fast pads lean over (1/s).</summary>
    private const float LeansOver = 5f;

    /// <summary>Treads in a row, which share a track.</summary>
    private sealed class Track
    {
        public readonly List<CarLayout.Runner> Treads = [];
        public readonly List<Entity> Rollers = [], Plates = [];
        public Vector3 Middle;
        public float Drop, Ran;
    }

    private sealed class Leg
    {
        public CarLayout.Runner At;
        /// <summary>Feet of one group step together.</summary>
        public int Group;
        public Entity Thigh = Entity.Null, Shin = Entity.Null, Foot = Entity.Null;
        /// <summary>The foot in its grid, and where it stands and left from in the space around the car.</summary>
        public Vector3 Shown;
        public Vector3D<double> Stands, Left;
        /// <summary>How much of its step is done. 1: it stands.</summary>
        public float Done = 1f;
        public bool Placed;
    }

    private sealed class Pad
    {
        public CarLayout.Runner At;
        public Entity Drawn = Entity.Null;
    }

    private sealed class View
    {
        public int Revision = -1;
        public BlockSide Forward;
        public Vector3 Center;
        public float Lean;
        public readonly List<Track> Tracks = [];
        public readonly List<Leg> Legs = [];
        public readonly List<Pad> Pads = [];
    }

    /// <summary>A car as it moves now.</summary>
    /// <param name="Out">From the coordinates of its blocks' space to the one around it.</param>
    private readonly record struct Moving(int Slot, ShipMotion Motion, SpacePose Out, Vector3D<double> Middle);

    private readonly Dictionary<Entity, View> _views = new();
    private readonly Dictionary<Entity, Entity> _driven = new();
    private readonly List<Entity> _scratch = [];

    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;
    public override int Order => -138; // after the cars have moved and their blocks are drawn

    private CarRulesPrototype Rules => _tanks.Rules;

    public override void Update(float deltaTime)
    {
        _driven.Clear();
        Core.World.Query(in Cars, (Entity e, ref CarComponent car) => _driven[car.Grid] = e);
        _scratch.Clear();
        Core.World.Query(in Grids, (Entity e) => _scratch.Add(e));
        foreach (var gone in _views.Keys.Where(e => !_scratch.Contains(e)).ToList())
        {
            Clear(_views[gone]);
            _views.Remove(gone);
        }
        foreach (var grid in _scratch) Show(grid, deltaTime);
    }

    private void Show(Entity e, float dt)
    {
        if (e.Get<BlockGridComponent>().Grid is not { } grid) return;
        if (!_views.TryGetValue(e, out var view)) _views[e] = view = new View();
        bool drives = _driven.TryGetValue(e, out var space);
        var car = drives ? space.Get<CarComponent>() : new CarComponent { Forward = view.Forward };
        int revision = grid.Chunks.Aggregate(17, (all, chunk) => HashCode.Combine(all, chunk.X, chunk.Y, chunk.Z, chunk.Revision));
        if (revision != view.Revision || car.Forward != view.Forward) Look(view, grid, revision, car.Forward);
        if (view.Tracks.Count + view.Legs.Count + view.Pads.Count == 0) return;

        var stands = e.Get<TransformComponent>();
        Moving? moving = null;
        if (drives)
        {
            var ship = space.Get<ShipComponent>();
            int slot = space.Get<SpaceComponent>().Slot;
            var middle = _spaces.Map.Middle(slot);
            moving = new Moving(slot, ship.Motion, new SpacePose(-middle, Quaternion<double>.Identity).Then(new SpacePose(_spaces.Map.Middle(ship.Around) + ship.Motion.Position, ship.Motion.Rotation)), middle);
        }
        Vector3 ahead = view.Forward.Normal();
        foreach (var track in view.Tracks) Show(track, stands, ahead, moving, dt);
        Walk(view, stands, ahead, moving, dt);

        float wants = car.Revs > 0f ? car.Gas * (car.Speed < -0.5f ? -1f : 1f) * Rules.PadLeans * MathF.PI / 180f : 0f;
        view.Lean += (wants - view.Lean) * (1f - MathF.Exp(-LeansOver * dt));
        var lean = Quaternion.CreateFromAxisAngle(Vector3.Cross(Vector3.UnitY, ahead), view.Lean);
        foreach (var pad in view.Pads) Put(ref pad.Drawn, Rules.PadView, stands, pad.At.At, lean);
    }

    /// <summary>Works out again what is on a grid.</summary>
    private void Look(View view, BlockGrid grid, int revision, BlockSide forward)
    {
        (view.Revision, view.Forward) = (revision, forward);
        var before = view.Legs.ToDictionary(l => l.At.Cell);
        foreach (var leg in view.Legs) Drop(leg.Thigh, leg.Shin, leg.Foot);
        view.Legs.Clear();
        Clear(view);
        if (!CarLayout.HasGear(grid, Core.Blocks)) return;
        var layout = CarLayout.Of(grid, Core.Blocks, forward);
        view.Center = layout.Center;
        Vector3 ahead = forward.Normal(), right = Vector3.Cross(ahead, Vector3.UnitY);

        foreach (var row in layout.Gear.Where(g => g.Part == CarPart.Tread).GroupBy(g => (g.Axis, g.Cell.Y, Vector3.Dot(g.At, g.Axis))))
        {
            Vector3 along = Vector3.Abs(Vector3.Cross(row.Key.Axis, Vector3.UnitY));
            Track? track = null;
            foreach (var tread in row.OrderBy(g => Vector3.Dot(g.At, along)))
            {
                if (track == null || Vector3.Distance(track.Treads[^1].At, tread.At) > 1.5f) view.Tracks.Add(track = new Track());
                track.Treads.Add(tread);
                track.Middle = (track.Treads[0].At + tread.At) * 0.5f;
            }
        }
        int[] rows = [0, 0];
        foreach (var at in layout.Gear.Where(g => g.Part == CarPart.Leg).OrderByDescending(g => Vector3.Dot(g.At, ahead)))
        {
            int side = Vector3.Dot(at.At - layout.Center, right) > 0f ? 1 : 0;
            var known = before.GetValueOrDefault(at.Cell);
            // The feet across from each other step together, like a trotting horse's.
            view.Legs.Add(new Leg { At = at, Group = (side + rows[side]++) % 2, Shown = known?.Shown ?? Home(at, layout.Center, Rules.LegKneels) });
        }
        foreach (var at in layout.Gear.Where(g => g.Part == CarPart.Pad)) view.Pads.Add(new Pad { At = at });
    }

    // ------------------------------------------------------------------ treads

    private void Show(Track track, in TransformComponent stands, Vector3 ahead, Moving? moving, float dt)
    {
        var rules = Rules;
        Vector3 axis = track.Treads[0].Axis, along = Vector3.Cross(Vector3.UnitY, axis);
        if (Vector3.Dot(along, ahead) < 0f) along = -along;
        if (moving is { } goes)
        {
            float wants = rules.TreadDrop;
            foreach (var tread in track.Treads)
                if (Under(goes, stands, tread.At + Vector3.UnitY * Over, Over + rules.TreadDrop + rules.TreadRadius, out float far)) wants = MathF.Min(wants, far - Over - rules.TreadRadius);
            wants = MathF.Max(wants, rules.TreadDrop - rules.TreadTravel);
            track.Drop = wants < track.Drop ? wants : MathF.Min(wants, track.Drop + Drops * dt);
            track.Ran += Vector3.Dot(Speed(goes, stands, track.Middle), along) * dt;
        }
        Vector3 middle = track.Middle - Vector3.UnitY * track.Drop;
        var set = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.Atan2(-axis.Z, axis.X));
        Resize(track.Rollers, track.Treads.Count);
        for (int i = 0; i < track.Treads.Count; i++)
        {
            var drawn = track.Rollers[i];
            Put(ref drawn, rules.TreadView, stands, track.Treads[i].At - Vector3.UnitY * track.Drop, set);
            track.Rollers[i] = drawn;
        }

        var loop = new TrackLoop(MathF.Max(0f, track.Treads.Count - 2f * rules.TreadRadius), rules.TreadRadius);
        int count = Math.Max(3, (int)MathF.Round(loop.Length / MathF.Max(rules.PlateEvery, 0.05f)));
        track.Ran -= MathF.Floor(track.Ran / loop.Length) * loop.Length;
        Resize(track.Plates, count);
        for (int i = 0; i < count; i++)
        {
            Vector2 at = loop.At(track.Ran + loop.Length * i / count, out var away);
            var plate = track.Plates[i];
            Put(ref plate, rules.PlateView, stands, middle + along * at.X + Vector3.UnitY * at.Y, Facing(along * away.X + Vector3.UnitY * away.Y, axis));
            track.Plates[i] = plate;
        }
    }

    private void Resize(List<Entity> drawn, int count)
    {
        while (drawn.Count < count) drawn.Add(Entity.Null);
        while (drawn.Count > count)
        {
            Drop(drawn[^1]);
            drawn.RemoveAt(drawn.Count - 1);
        }
    }

    // ------------------------------------------------------------------ legs

    /// <summary>Where a foot stands best, so far under the middle of its block.</summary>
    private Vector3 Home(in CarLayout.Runner leg, Vector3 center, float under)
    {
        Vector3 out_ = leg.Axis.LengthSquared() > 0.1f ? leg.Axis : (leg.At - center) with { Y = 0f };
        out_ = out_.LengthSquared() > 1e-4f ? Vector3.Normalize(out_) : Vector3.Zero;
        return leg.At + out_ * Rules.FootOut - Vector3.UnitY * under;
    }

    private void Walk(View view, in TransformComponent stands, Vector3 ahead, Moving? moving, float dt)
    {
        var rules = Rules;
        Vector3 aside = Vector3.Cross(Vector3.UnitY, ahead);
        foreach (var leg in view.Legs)
        {
            if (moving is { } goes) Step(view, leg, stands, goes, dt);
            else leg.Placed = false;
            Vector3 hip = leg.At.At - Vector3.UnitY * rules.HipDrop;
            var (knee, ankle) = LegStep.Bend(rules, hip, leg.Shown + Vector3.UnitY * rules.Ankle, ahead);
            Put(ref leg.Thigh, rules.ThighView, stands, (hip + knee) * 0.5f, Facing(hip - knee, aside));
            Put(ref leg.Shin, rules.ShinView, stands, (knee + ankle) * 0.5f, Facing(knee - ankle, aside));
            Put(ref leg.Foot, rules.FootView, stands, ankle - Vector3.UnitY * (rules.Ankle * 0.5f), Facing(Vector3.UnitY, aside));
        }
    }

    private void Step(View view, Leg leg, in TransformComponent stands, in Moving goes, float dt)
    {
        var rules = Rules;
        Vector3 home = Home(leg.At, view.Center, 0f), moves = Speed(goes, stands, home) with { Y = 0f };
        if (!Ground(goes, stands, home, out var best))
        {
            // Nothing to stand on: it hangs.
            (leg.Shown, leg.Placed, leg.Done) = (home - Vector3.UnitY * rules.LegStands, false, 1f);
            return;
        }
        if (!leg.Placed) (leg.Placed, leg.Done, leg.Stands) = (true, 1f, Out(goes, stands, best));

        Vector3 off = (In(goes, stands, leg.Stands) - best) with { Y = 0f };
        bool others = view.Legs.Any(l => l.Group != leg.Group && l.Done < 1f);
        if (leg.Done >= 1f && (LegStep.Due(rules, off, moves) && !others || LegStep.Overdue(rules, off))) (leg.Done, leg.Left) = (0f, leg.Stands);
        if (leg.Done < 1f)
        {
            leg.Done = MathF.Min(1f, leg.Done + dt / MathF.Max(rules.StepTime, 1e-3f));
            // Where it will stand best once it is down, and a little ahead of that.
            var to = home + moves * ((1f - leg.Done) * rules.StepTime) + LegStep.Lead(rules, moves);
            leg.Stands = Out(goes, stands, Ground(goes, stands, to, out var there) ? there : best);
            leg.Shown = Vector3.Lerp(In(goes, stands, leg.Left), In(goes, stands, leg.Stands), leg.Done) + Vector3.UnitY * LegStep.Height(rules, leg.Done);
        }
        else leg.Shown = In(goes, stands, leg.Stands);
    }

    /// <summary>The ground under a place at the height of a leg's block, within its reach.</summary>
    private bool Ground(in Moving goes, in TransformComponent stands, Vector3 at, out Vector3 ground)
    {
        bool found = Under(goes, stands, at, Rules.HipDrop + Rules.Thigh + Rules.Shin, out float far);
        ground = at - Vector3.UnitY * far;
        return found;
    }

    // ------------------------------------------------------------------ places

    private static Vector3D<double> Out(in Moving goes, in TransformComponent stands, Vector3 at) => goes.Out.Of(BlockGridSystem.ToWorld(stands, at));
    private static Vector3 In(in Moving goes, in TransformComponent stands, in Vector3D<double> at) => BlockGridSystem.ToGrid(stands, goes.Out.Back.Of(at));

    /// <summary>How fast a place on a car goes over the ground (m/s), in the axes of its grid.</summary>
    private static Vector3 Speed(in Moving goes, in TransformComponent stands, Vector3 at)
    {
        var speed = goes.Motion.VelocityAt(BlockGridSystem.ToWorld(stands, at) - goes.Middle);
        return Vector3.Transform(Vector3D.Transform(speed, Quaternion<double>.Conjugate(goes.Motion.Rotation)).ToFloat(), Quaternion.Conjugate(stands.Rotation));
    }

    /// <summary>How far under a place on a car something solid is.</summary>
    private bool Under(in Moving goes, in TransformComponent stands, Vector3 at, float most, out float far)
    {
        far = most;
        if (Core.WorldQuery is not ShipWorldQuery world) return false;
        Vector3 down = Vector3.Transform(Vector3.Transform(-Vector3.UnitY, stands.Rotation), goes.Out.TurnFloat);
        if (!world.RaycastFor(goes.Slot, Out(goes, stands, at), down, most, out var hit)) return false;
        far = hit.Distance;
        return true;
    }

    /// <summary>Turns a model's Y there, and its X as far as it can toward <paramref name="aside"/>.</summary>
    private static Quaternion Facing(Vector3 up, Vector3 aside)
    {
        up = Vector3.Normalize(up);
        aside -= up * Vector3.Dot(aside, up);
        if (up.LengthSquared() is not > 0.5f || aside.LengthSquared() < 1e-6f) return Quaternion.Identity;
        aside = Vector3.Normalize(aside);
        Vector3 back = Vector3.Cross(aside, up);
        return Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(new Matrix4x4(aside.X, aside.Y, aside.Z, 0f, up.X, up.Y, up.Z, 0f, back.X, back.Y, back.Z, 0f, 0f, 0f, 0f, 1f)));
    }

    private void Put(ref Entity drawn, string proto, in TransformComponent stands, Vector3 at, Quaternion turn)
    {
        if (!SkeletonHierarchy.IsAlive(drawn)) drawn = Proto.SpawnFromPrototype(proto);
        if (!SkeletonHierarchy.IsAlive(drawn)) return;
        ref var t = ref drawn.Get<TransformComponent>();
        (t.Position, t.Rotation) = (BlockGridSystem.ToWorld(stands, at), Quaternion.Normalize(stands.Rotation * turn));
        t.WorldMatrix = t.LocalMatrix;
    }

    private void Clear(View view)
    {
        foreach (var track in view.Tracks) { Drop([.. track.Rollers]); Drop([.. track.Plates]); }
        foreach (var leg in view.Legs) Drop(leg.Thigh, leg.Shin, leg.Foot);
        foreach (var pad in view.Pads) Drop(pad.Drawn);
        view.Tracks.Clear();
        view.Legs.Clear();
        view.Pads.Clear();
    }

    private void Drop(params ReadOnlySpan<Entity> drawn)
    {
        foreach (var e in drawn) if (SkeletonHierarchy.IsAlive(e)) DespawnEntity(e);
    }
}
