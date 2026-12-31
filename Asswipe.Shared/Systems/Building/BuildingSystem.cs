using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Building;
using Asswipe.Shared.Components.Inventory;
using Asswipe.Shared.Components.Items;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Components.Spills;
using Asswipe.Shared.Data.Building;
using Asswipe.Shared.Data.Gravity;
using Asswipe.Shared.Data.Items;
using Asswipe.Shared.Data.Spills;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Building;
using Asswipe.Shared.Machines;
using Asswipe.Shared.Physics;
using Asswipe.Shared.Prototypes.Building;
using Asswipe.Shared.Systems.Cars;
using Asswipe.Shared.Systems.Movement;
using Asswipe.Shared.Systems.Tools;
using Silk.NET.Maths;

namespace Asswipe.Shared.Systems.Building;

/// <summary>
/// Hand-building for loose items, machine shells, panel sockets, and mending/unbolting (<see cref="BuildStepPrototype"/>).
/// Continuous point-to-point structural vehicle frames are built via <c>CraftFrameBuilder</c> / <c>InGameFrameBuildSystem</c>.
/// </summary>
public sealed class BuildingSystem : EntitySystem
{
    [Dependency] private ToolSystem _tools = default!;
    [Dependency] private BuildStockSystem _stock = default!;
    [Dependency] private MachineShellSystem _shells = default!;
    [Dependency] private MendSystem _mending = default!;

    public override ExecutionPhase Phase => ExecutionPhase.Main;

    private static readonly QueryDescription Shells = new QueryDescription().WithAll<MachineShellComponent, TransformComponent>();
    private static readonly QueryDescription Socketed = new QueryDescription().WithAll<PanelSocketsComponent, TransformComponent>();

    private readonly Dictionary<(Entity On, SpillCell Cell, CardinalSide Side, CardinalSide Edge, string Move), float> _begun = new();

    private BuildCatalog? _catalog;
    private BuildRulesPrototype? _rules;

    public BuildCatalog Catalog => _catalog ??= new BuildCatalog(Proto.EnumeratePrototypes<BuildStepPrototype>());
    public BuildRulesPrototype Rules => _rules ??= Proto.TryIndex<BuildRulesPrototype>(BuildRulesPrototype.DefaultId) ?? new BuildRulesPrototype();

    public static Vector3D<double> Shoulders(Entity actor, BuildRulesPrototype rules) => CombatMovementSystem.Above(actor, rules.Shoulders);

    public BuildMove? MoveAt(Entity held, in BuildPlace place, int turn)
    {
        if (place.Item == Entity.Null) return null;
        var (item, point) = (place.Item, place.Point);
        var next = Usable(item) ? Best(Catalog.OnItem(BuildStockSystem.IdOf(item)), held, turn, move => Enough(item, move) && MachineShellSystem.Fits(item, point, move, held)) : null;
        if (next is { Undo: false } || !_stock.Loose(item)) return next;
        var mend = Best(Catalog.Mends, held, turn, move => _mending.Fits(item, move.Step));
        return next != null && mend is not { Step.Unbolts: false } ? next : mend;
    }

    private BuildMove? Best(IReadOnlyList<BuildMove> moves, Entity held, int turn, Func<BuildMove, bool>? also = null)
    {
        BuildMove? best = null;
        int bonus = int.MinValue;
        foreach (var move in moves)
        {
            if (move.Turn is { } way && way != turn || also?.Invoke(move) == false) continue;
            int suits;
            if (move.Uses.Count > 0)
            {
                if (!BuildStockSystem.Holds(held, move.Uses)) continue;
                suits = 0;
            }
            else if (_tools.Fit(held, move.Needs) is { Able: true } fit) suits = fit.Bonus;
            else continue;
            if (best != null && (best.Undo == move.Undo ? suits <= bonus : move.Undo)) continue;
            (best, bonus) = (move, suits);
        }
        return best;
    }

    private static bool Enough(Entity item, BuildMove move) =>
        move.Undo || move.Step.Takes <= 1 || (item.Has<BuildMaterialComponent>() && item.Get<BuildMaterialComponent>().Count >= move.Step.Takes);

    private bool Usable(Entity item) => _stock.Loose(item) && !(item.Has<FluidVesselComponent>() && item.Get<FluidVesselComponent>().Total > 1e-6);

    public float SecondsOf(BuildMove move, Entity held) =>
        MathF.Max(0.05f, move.Uses.Count > 0 ? move.Seconds : _tools.Fit(held, move.Needs).Seconds(move.Seconds, _tools.Rules));

    public BuildPlace? Find(Entity actor, Entity held, Vector3D<double> origin, Vector3 direction, float most, int turn)
    {
        Vector3 dir = Vector3.Normalize(direction);
        var from = Shoulders(actor, Rules);
        var hit = default(WorldHit);
        bool lands = Core.WorldQuery is { } world && world.RaycastWorld(origin, dir, most, out hit);
        float far = most;
        if (lands) most = MathF.Min(most, hit.Distance + 0.05f);
        BuildPlace? found = null;
        float best = most;

        Core.World.Query(in Shells, (Entity e, ref MachineShellComponent shell, ref TransformComponent t) =>
        {
            Vector3 localO = Vector3.Transform((origin - t.Position).ToFloat(), Quaternion.Inverse(t.Rotation));
            if (!MachineShells.Hit(shell, localO, Vector3.Transform(dir, Quaternion.Inverse(t.Rotation)), out _, out float distance)) return;
            var place = new BuildPlace(Entity.Null, default, CardinalSide.Down, e, origin + (dir * distance).ToDouble());
            if (distance >= best || (place.Point - from).Length > Rules.Reach || MoveAt(held, place, turn) == null) return;
            (best, found) = (distance, place);
        });
        Core.World.Query(in Socketed, (Entity e, ref TransformComponent t) =>
        {
            if (PanelSockets.Hit(e, origin, dir) is not { } distance) return;
            if (distance >= (lands && found == null && hit.Surface == e ? far : best)) return;
            var place = new BuildPlace(Entity.Null, default, CardinalSide.Down, e, origin + (dir * distance).ToDouble());
            if ((place.Point - from).Length > Rules.Reach || MoveAt(held, place, turn) == null) return;
            (best, found) = (distance, place);
        });
        foreach (var e in _mending.Things())
        {
            if (MendSystem.Hit(e, origin, dir) is not { } distance || distance >= (lands && found == null && hit.Surface == e ? far : best)) continue;
            var place = new BuildPlace(Entity.Null, default, CardinalSide.Down, e, origin + (dir * distance).ToDouble());
            if ((PointOf(place) - from).Length > Rules.Reach || MoveAt(held, place, turn) == null) continue;
            (best, found) = (distance, place);
        }
        return found;
    }

    public static Vector3D<double> PointOf(in BuildPlace place)
    {
        if (place.Item != Entity.Null) return place.Item.Has<MachineComponent>() ? place.Point : place.Item.Get<TransformComponent>().Position;
        return place.Point;
    }

    public float? Work(Entity actor, Entity held, in BuildPlace place, int turn, float seconds)
    {
        if (Advance(actor, held, place, turn, seconds, out var move) is not { } done) return null;
        var point = PointOf(place);
        Vector3 aside = (Shoulders(actor, Rules) - point).ToFloat();
        var ev = new BuildWorkedEvent(move!, point + (aside * MathF.Min(1f, 0.1f / MathF.Max(aside.Length(), 0.01f))).ToDouble(), seconds);
        RaiseLocalEvent(actor, ref ev, broadcast: true);
        if (done >= 1f) Finish(actor, held, place, move!);
        return done;
    }

    public float? Advance(Entity actor, Entity held, in BuildPlace place, int turn, float seconds, out BuildMove? move)
    {
        move = MoveAt(held, place, turn);
        if (move == null) return null;
        var key = KeyOf(actor, place, move);
        const float enough = 0.999f;
        float done = _begun.GetValueOrDefault(key) + seconds / SecondsOf(move, held);
        if (done < enough) { _begun[key] = done; return done; }
        _begun.Remove(key);
        return 1f;
    }

    public float Begun(Entity actor, in BuildPlace place, BuildMove move) =>
        _begun.GetValueOrDefault(KeyOf(actor, place, move));

    private static (Entity, SpillCell, CardinalSide, CardinalSide, string) KeyOf(Entity actor, in BuildPlace place, BuildMove move) =>
        (place.Item != Entity.Null ? place.Item : actor,
            move.Step.Shell != ShellWork.None ? new SpillCell(MachineShellSystem.KeyOf(place.Item, place.Point, move.Step.Shell), 0, 0) : place.Cell,
            place.Side, default, move.Id);

    private void Finish(Entity actor, Entity held, in BuildPlace place, BuildMove move)
    {
        var point = PointOf(place);
        Vector3 aside = (Shoulders(actor, Rules) - point).ToFloat();
        var lands = point + (aside.LengthSquared() > 1e-4f ? Vector3.Normalize(aside) * 0.4f : Vector3.Zero).ToDouble();
        int? quality = 0;
        if (!move.Undo)
        {
            var roll = new BuildRollEvent(actor, move.Step, move.Uses.Count > 0 ? 0 : _tools.Fit(held, move.Needs).Bonus);
            RaiseLocalEvent(ref roll);
            quality = roll.Quality;
        }
        if (quality is not { } made)
        {
            Ruin(actor, held, place, move, lands);
            var failed = new BuildStepDoneEvent(move.Step.ID, move.Undo, Entity.Null, null);
            RaiseLocalEvent(actor, ref failed, broadcast: true);
            return;
        }
        if (move.Step.Mends > 0f || move.Step.Unbolts)
        {
            if (place.Item != Entity.Null) _mending.Mend(place.Item, move.Step);
        }
        else if (move.Step.Shell != ShellWork.None) _shells.Finish(actor, place.Item, place.Point, move, held, lands);
        else if (place.Item != Entity.Null) FinishItem(actor, place.Item, move, made);

        if (move.Uses.Count > 0) _stock.Take(actor, held, move.Uses.First().Value);
        foreach (var (material, count) in move.Gives) _stock.Give(actor, material, count, lands);
        var ev = new BuildStepDoneEvent(move.Step.ID, move.Undo, Entity.Null, quality);
        RaiseLocalEvent(actor, ref ev, broadcast: true);
    }

    public float IntegrityAt(in BuildPlace place) => place.Item != Entity.Null ? MendSystem.IntegrityOf(place.Item) : 1f;

    private void Ruin(Entity actor, Entity held, in BuildPlace place, BuildMove move, Vector3D<double> lands)
    {
        if (move.Uses.Count > 0)
        {
            var (material, count) = move.Uses.First();
            _stock.Take(actor, held, count);
            _stock.Scrap(actor, material, count, lands);
        }
        else if (place.Item != Entity.Null && place.Item.Has<BuildMaterialComponent>())
        {
            _stock.Take(actor, place.Item, move.Step.Takes);
            _stock.Scrap(actor, move.From, move.Step.Takes, lands);
        }
    }

    private void FinishItem(Entity actor, Entity item, BuildMove move, int quality)
    {
        var at = item.Get<TransformComponent>().Position;
        var before = item.Has<BuildPartComponent>() ? item.Get<BuildPartComponent>() : new BuildPartComponent();
        Quaternion? stood = item.Has<ItemComponent>() ? null : item.Get<TransformComponent>().Rotation;
        _stock.Take(actor, item, move.Undo ? 1 : move.Step.Takes);
        if (move.To.Length == 0) return;
        if (Proto.TryIndex<BuildMaterialPrototype>(move.To) != null)
        {
            if (move.Step.Undo?.Gives == null) _stock.Give(actor, move.To, move.Step.Takes, at);
        }
        else _stock.Make(move.To, at, made =>
        {
            if (!made.Has<ItemComponent>())
            {
                Vector3 to = (Shoulders(actor, Rules) - at).ToFloat();
                made.Get<TransformComponent>().Rotation = stood ?? Upright.Facing(CombatMovementSystem.UpOf(actor), to);
            }
            if (!made.Has<BuildPartComponent>()) return;
            ref var part = ref made.Get<BuildPartComponent>();
            (part.Quality, part.Steps) = (before.Quality + (move.Undo ? 0 : quality), before.Steps + (move.Undo ? 0 : 1));
            if (ItemQuality.Average(part.Quality, part.Steps) is var average && average != 0) AddComponent(made, new ItemQualityComponent { Quality = average });
        });
    }

    [Event]
    public void OnDeleted(ref EntityBeforeDeletedEvent ev)
    {
        var gone = ev.Entity;
        foreach (var key in _begun.Keys.Where(k => k.On == gone).ToList()) _begun.Remove(key);
    }
}
