using Asswipe.Shared.Data.Gravity;
using Asswipe.Shared.Systems.Movement;
using Silk.NET.Maths;
using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Blocks;
using Asswipe.Shared.Components.Building;
using Asswipe.Shared.Components.Items;
using Asswipe.Shared.Components.Inventory;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Components.Maps;
using Asswipe.Shared.Components.Spills;
using Asswipe.Shared.Data.Blocks;
using Asswipe.Shared.Data.Building;
using Asswipe.Shared.Data.Items;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Blocks;
using Asswipe.Shared.Events.Building;
using Asswipe.Shared.Machines;
using Asswipe.Shared.Physics;
using Asswipe.Shared.Prototypes.Building;
using Asswipe.Shared.Systems.Blocks;
using Asswipe.Shared.Systems.Cars;
using Asswipe.Shared.Systems.Space;
using Asswipe.Shared.Systems.Tools;

namespace Asswipe.Shared.Systems.Building;

/// <summary>
/// Building by hand. What is held and where it is put decide what is made (<see cref="BuildStepPrototype"/>); there is no
/// list to pick from. The object itself is the only record, so anyone can carry on with it. It runs where the world does:
/// on the server, or in single player. A client only asks it what would happen.
/// </summary>
public sealed class BuildingSystem : EntitySystem
{
    [Dependency] private BlockGridSystem _blocks = default!;
    [Dependency] private SpaceSystem _spaces = default!;
    [Dependency] private ToolSystem _tools = default!;
    [Dependency] private BuildStockSystem _stock = default!;
    [Dependency] private MachineShellSystem _shells = default!;
    [Dependency] private MendSystem _mending = default!;

    public override ExecutionPhase Phase => ExecutionPhase.Main;

    private static readonly QueryDescription Grids = new QueryDescription().WithAll<BlockGridComponent, TransformComponent>();
    private static readonly QueryDescription Shells = new QueryDescription().WithAll<MachineShellComponent, TransformComponent>();
    private static readonly QueryDescription Socketed = new QueryDescription().WithAll<PanelSocketsComponent, TransformComponent>();

    /// <summary>Seconds of work done on things that are not finished, by thing and step.</summary>
    private readonly Dictionary<(Entity On, BlockCell Cell, BlockSide Side, BlockSide Edge, string Move), float> _begun = new();
    /// <summary>How level ground has to be to build on: the upward part of its normal.</summary>
    private const float Level = 0.9f;

    private BuildCatalog? _catalog;
    private BuildRulesPrototype? _rules;

    public BuildCatalog Catalog => _catalog ??= new BuildCatalog(Proto.EnumeratePrototypes<BuildStepPrototype>());
    public BuildRulesPrototype Rules => _rules ??= Proto.TryIndex<BuildRulesPrototype>(BuildRulesPrototype.DefaultId) ?? new BuildRulesPrototype();

    public static Vector3D<double> Shoulders(Entity actor, BuildRulesPrototype rules) => CombatMovementSystem.Above(actor, rules.Shoulders);

    // ------------------------------------------------------------------ what can be done

    /// <summary>What someone holding this would do there, or null when it doesn't fit.</summary>
    public BuildMove? MoveAt(Entity held, in BuildPlace place, int turn)
    {
        if (place.Item != Entity.Null) {
            var (item, point) = (place.Item, place.Point);
            var next = Usable(item) ? Best(Catalog.OnItem(BuildStockSystem.IdOf(item)), held, turn, null, move => Enough(item, move) && MachineShellSystem.Fits(item, point, move, held)) : null;
            if (next is { Undo: false } || !_stock.Loose(item)) return next;
            var mend = Best(Catalog.Mends, held, turn, null, move => _mending.Fits(item, move.Step));
            // What sits right there comes off before the whole thing does.
            return next != null && mend is not { Step.Unbolts: false } ? next : mend;
        }
        if (place.OnGround) return Best(Catalog.OnBlock(string.Empty), held, turn, null);
        if (!_blocks.TryGrid(place.Grid, out var grid)) return null;
        string block = grid.IdOf(grid[place.Cell]);
        if (block.Length == 0 && !BuildAim.Fixed(grid, Core.Blocks, place.Cell, place.Side)) return null;
        return MoveOn(held, block, turn, StateOf(grid, place.Cell, place.Side, place.Edge, block));
    }

    /// <summary>The same for a kind of block, without looking at what is around it.</summary>
    public BuildMove? MoveOn(Entity held, string block, int turn, SideState side)
    {
        var next = Best(Catalog.OnBlock(block), held, turn, side);
        if (next is { Undo: false } || side.Integrity >= 1f) return next;
        return Best(Catalog.Mends, held, turn, side with { Bare = true }, move => move.Step is { Bolts: false, Unbolts: false } && MendSystem.Helps(side.Integrity, move.Step)) ?? next;
    }

    /// <summary>What is on one side of a block that is covered side by side, or how one edge of a plate is.</summary>
    /// <param name="Bare">Nothing is on any side.</param>
    public readonly record struct SideState(bool Covered, bool Welded, bool Bare = true, float Integrity = 1f);

    /// <summary>A block without any record of it counts as covered and welded all around.</summary>
    private SideState StateOf(BlockGrid grid, BlockCell cell, BlockSide side, BlockSide edge, string block)
    {
        ushort detail = grid.DetailAt(cell);
        float whole = block.Length > 0 ? (float)grid.IntegrityAt(cell) : 1f;
        return Core.Blocks.Find(block) switch
        {
            { Covers: true } => new(new BlockSkin(detail).Covered(side), new BlockSkin(detail).Welded(side), detail == 0, whole),
            { Seams: > 0f } => new(true, (detail & edge.Bit()) != 0, detail == 0, whole),
            _ => new(true, true, Integrity: whole),
        };
    }

    private BuildMove? Best(IReadOnlyList<BuildMove> moves, Entity held, int turn, SideState? side, Func<BuildMove, bool>? also = null)
    {
        BuildMove? best = null;
        int bonus = int.MinValue;
        foreach (var move in moves)
        {
            if (move.Turn is { } way && way != turn || also?.Invoke(move) == false) continue;
            if (move.Step.Side == BuildSide.None && side is { Bare: false }) continue; // the sheets come off first
            if (move.Step.Side != BuildSide.None)
            {
                if (side is not { } now) continue;
                bool fits = (move.Step.Side, move.Undo) switch
                {
                    (BuildSide.Cover, false) => !now.Covered,
                    (BuildSide.Cover, true) => now is { Covered: true, Welded: false },
                    (_, false) => now is { Covered: true, Welded: false },
                    _ => now.Welded,
                };
                if (!fits) continue;
            }
            int suits;
            if (move.Uses.Count > 0)
            {
                if (!BuildStockSystem.Holds(held, move.Uses)) continue;
                suits = 0;
            }
            else if (_tools.Fit(held, move.Needs) is { Able: true } fit) suits = fit.Bonus;
            else continue;
            // Going on comes before taking apart.
            if (best != null && (best.Undo == move.Undo ? suits <= bonus : move.Undo)) continue;
            (best, bonus) = (move, suits);
        }
        return best;
    }

    private static bool Enough(Entity item, BuildMove move) =>
        move.Undo || move.Step.Takes <= 1 || item.Has<BuildMaterialComponent>() && item.Get<BuildMaterialComponent>().Count >= move.Step.Takes;

    /// <summary>Lying around, and not holding any fluid.</summary>
    private bool Usable(Entity item) => _stock.Loose(item) && !(item.Has<FluidVesselComponent>() && item.Get<FluidVesselComponent>().Total > 1e-6);

    /// <summary>Seconds a move takes with what is held.</summary>
    public float SecondsOf(BuildMove move, Entity held) =>
        MathF.Max(0.05f, move.Uses.Count > 0 ? move.Seconds : _tools.Fit(held, move.Needs).Seconds(move.Seconds, _tools.Rules));

    // ------------------------------------------------------------------ where

    /// <summary>The place on a ship, or on bare ground, that a line from the eye points at and where what is held fits.</summary>
    public BuildPlace? Find(Entity actor, Entity held, Vector3D<double> origin, Vector3 direction, float most, int turn)
    {
        Vector3 dir = Vector3.Normalize(direction);
        var from = Shoulders(actor, Rules);
        var hit = default(WorldHit);
        bool lands = Core.WorldQuery is { } world && world.RaycastWorld(origin, dir, most, out hit);
        float far = most;
        if (lands) most = MathF.Min(most, hit.Distance + BuildAim.Behind);
        BuildPlace? found = null;
        float best = most;
        Core.World.Query(in Grids, (Entity e, ref BlockGridComponent g, ref TransformComponent t) =>
        {
            var back = Quaternion.Inverse(t.Rotation);
            Vector3 local = BlockGridSystem.ToGrid(t, origin), along = Vector3.Transform(dir, back), body = BlockGridSystem.ToGrid(t, from);
            var grid = g.Grid;
            var spot = BuildAim.Find(grid, Core.Blocks, local, along, best,
                (at, block) => MoveOn(held, block, turn, StateOf(grid, at.Cell, at.Side, at.Edge, block)) != null, p => Vector3.Distance(p, body) <= Rules.Reach);
            if (spot is not { } at) return;
            best = Vector3.Distance(at.Point, local);
            found = new BuildPlace(e, at.Cell, at.Side, Entity.Null, origin + (dir * best).ToDouble(), Edge: at.Edge);
        });
        Core.World.Query(in Shells, (Entity e, ref MachineShellComponent shell, ref TransformComponent t) =>
        {
            if (!MachineShells.Hit(shell, BlockGridSystem.ToGrid(t, origin), Vector3.Transform(dir, Quaternion.Inverse(t.Rotation)), out _, out float distance)) return;
            var place = new BuildPlace(Entity.Null, default, BlockSide.Down, e, origin + (dir * distance).ToDouble());
            if (distance >= best || (place.Point - from).Length > Rules.Reach || MoveAt(held, place, turn) == null) return;
            (best, found) = (distance, place);
        });
        Core.World.Query(in Socketed, (Entity e, ref TransformComponent t) =>
        {
            if (PanelSockets.Hit(e, origin, dir) is not { } distance) return;
            // A socket can be in a recess, behind the front of the machine's own box.
            if (distance >= (lands && found == null && hit.Surface == e ? far : best)) return;
            var place = new BuildPlace(Entity.Null, default, BlockSide.Down, e, origin + (dir * distance).ToDouble());
            if ((place.Point - from).Length > Rules.Reach || MoveAt(held, place, turn) == null) return;
            (best, found) = (distance, place);
        });
        foreach (var e in _mending.Things())
        {
            if (MendSystem.Hit(e, origin, dir) is not { } distance || distance >= (lands && found == null && hit.Surface == e ? far : best)) continue;
            var place = new BuildPlace(Entity.Null, default, BlockSide.Down, e, origin + (dir * distance).ToDouble());
            if ((PointOf(place) - from).Length > Rules.Reach || MoveAt(held, place, turn) == null) continue;
            (best, found) = (distance, place);
        }
        if (found != null) return found;

        if (!lands || hit.Normal.Y < Level) return null;
        var point = origin + (dir * hit.Distance).ToDouble();
        if ((point - from).Length > Rules.Reach || !Alone(point) || Best(Catalog.OnBlock(string.Empty), held, turn, null) == null) return null;
        Vector3 facing = Vector3.Transform(Vector3.UnitZ, actor.Get<TransformComponent>().Rotation);
        return new BuildPlace(Entity.Null, default, BlockSide.Down, Entity.Null, point, MathF.Atan2(facing.X, facing.Z));
    }

    /// <summary>No ship is near enough to join.</summary>
    public bool Alone(Vector3D<double> point)
    {
        bool alone = true;
        int far = (int)MathF.Ceiling(Rules.Apart);
        Core.World.Query(in Grids, (Entity e, ref BlockGridComponent g, ref TransformComponent t) =>
        {
            var at = BlockCell.At(BlockGridSystem.ToGrid(t, point));
            for (int x = -far; x <= far && alone; x++)
            for (int y = -far; y <= far && alone; y++)
            for (int z = -far; z <= far && alone; z++)
                alone &= g.Grid[new BlockCell(at.X + x, at.Y + y, at.Z + z)].IsEmpty;
        });
        return alone;
    }

    /// <summary>Where the work at a place is, in the world.</summary>
    public static Vector3D<double> PointOf(in BuildPlace place)
    {
        if (place.Item != Entity.Null) return place.Item.Has<MachineComponent>() ? place.Point : place.Item.Get<TransformComponent>().Position;
        if (place.OnGround) return place.Point;
        var t = place.Grid.Get<TransformComponent>();
        return BlockGridSystem.ToWorld(t, place.Cell.Center + place.Side.Normal() * 0.5f);
    }

    // ------------------------------------------------------------------ working

    /// <summary>
    /// Works at a place for a while. Work that isn't finished stays as far as it got. Returns the share (0..1) that is done
    /// now, or null when there is nothing to do there with this.
    /// </summary>
    public float? Work(Entity actor, Entity held, in BuildPlace place, int turn, float seconds)
    {
        if (Advance(actor, held, place, turn, seconds, out var move) is not { } done) return null;
        var point = PointOf(place);
        Vector3 aside = (Shoulders(actor, Rules) - point).ToFloat();
        // On the side whoever works is on: the point itself lies right between two cells.
        var ev = new BuildWorkedEvent(move!, point + (aside * MathF.Min(1f, 0.1f / MathF.Max(aside.Length(), 0.01f))).ToDouble(), seconds);
        RaiseLocalEvent(actor, ref ev, broadcast: true);
        if (done >= 1f) Finish(actor, held, place, move!);
        return done;
    }

    /// <summary>Counts work without making anything of it: all a client does, while it waits for the server.</summary>
    public float? Advance(Entity actor, Entity held, in BuildPlace place, int turn, float seconds, out BuildMove? move)
    {
        move = MoveAt(held, place, turn);
        if (move == null) return null;
        var key = KeyOf(actor, place, move);
        const float enough = 0.999f; // many small steps don't add up to exactly 1
        float done = _begun.GetValueOrDefault(key) + seconds / SecondsOf(move, held);
        if (done < enough)
        {
            _begun[key] = done;
            return done;
        }
        _begun.Remove(key);
        return 1f;
    }

    /// <summary>How far (0..1) a move is that was left half done.</summary>
    public float Begun(Entity actor, in BuildPlace place, BuildMove move) =>
        _begun.GetValueOrDefault(KeyOf(actor, place, move));

    /// <summary>What work is counted on. On the ground there is nothing yet but whoever does it.</summary>
    private static (Entity, BlockCell, BlockSide, BlockSide, string) KeyOf(Entity actor, in BuildPlace place, BuildMove move) =>
        (place.Item != Entity.Null ? place.Item : place.OnGround ? actor : place.Grid,
            move.Step.Shell != ShellWork.None ? new BlockCell(MachineShellSystem.KeyOf(place.Item, place.Point, move.Step.Shell), 0, 0) : place.Cell, place.Side, move.Step.Side == BuildSide.Seam ? place.Edge : default, move.Id);

    private void Finish(Entity actor, Entity held, in BuildPlace place, BuildMove move)
    {
        var point = PointOf(place);
        Vector3 aside = (Shoulders(actor, Rules) - point).ToFloat();
        // What comes off lands on the side of whoever does it.
        var lands = point + (aside.LengthSquared() > 1e-4f ? Vector3.Normalize(aside) * 0.4f : Vector3.Zero).ToDouble();
        var on = place.Grid;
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
            var failed = new BuildStepDoneEvent(move.Step.ID, move.Undo, on, null);
            RaiseLocalEvent(actor, ref failed, broadcast: true);
            return;
        }
        if (move.Step.Mends > 0f || move.Step.Unbolts) Mend(place, move.Step);
        else if (move.Step.Shell != ShellWork.None) _shells.Finish(actor, place.Item, place.Point, move, held, lands);
        else if (place.Item != Entity.Null) FinishItem(actor, place.Item, move, made);
        else
        {
            if (place.OnGround) on = Begin(place);
            if (on == Entity.Null || !_blocks.TryGrid(on, out var grid)) return;
            FinishBlock(on, grid, place, move);
        }
        if (move.Uses.Count > 0) _stock.Take(actor, held, move.Uses.First().Value);
        foreach (var (material, count) in move.Gives) _stock.Give(actor, material, count, lands);
        var ev = new BuildStepDoneEvent(move.Step.ID, move.Undo, on, quality);
        RaiseLocalEvent(actor, ref ev, broadcast: true);
        if (on != Entity.Null && on.Has<BuiltGridComponent>() && on.Get<BlockGridComponent>().Grid.BlockCount == 0) DespawnEntity(on);
    }

    private void Mend(in BuildPlace place, BuildStepPrototype step)
    {
        if (place.Item != Entity.Null) _mending.Mend(place.Item, step);
        else if (_blocks.TryGrid(place.Grid, out var grid)) _blocks.ApplyDamage(place.Grid, place.Cell, MendSystem.After((float)grid.IntegrityAt(place.Cell), step));
    }

    /// <summary>How whole (0..1) what is at a place is.</summary>
    public float IntegrityAt(in BuildPlace place) => place.Item != Entity.Null ? MendSystem.IntegrityOf(place.Item)
        : _blocks.TryGrid(place.Grid, out var grid) ? (float)grid.IntegrityAt(place.Cell) : 1f;

    private void FinishBlock(Entity ent, BlockGrid grid, in BuildPlace place, BuildMove move)
    {
        if (move.Step.Side == BuildSide.None)
        {
            if (move.To.Length == 0) _blocks.Break(ent, place.Cell);
            else if (grid[place.Cell].IsEmpty) _blocks.Place(ent, place.Cell, move.To, place.Side);
            else _blocks.Swap(ent, place.Cell, move.To);
            return;
        }
        if (move.Step.Side == BuildSide.Seam)
        {
            WeldSeam(ent, grid, place, move);
            return;
        }
        var skin = Core.Blocks.Find(grid.IdOf(grid[place.Cell])) is { Covers: true } ? new BlockSkin(grid.DetailAt(place.Cell)) : BlockSkin.Whole;
        skin = move.Step.Side == BuildSide.Cover ? skin.WithCover(place.Side, !move.Undo) : skin.WithWeld(place.Side, !move.Undo);
        // Welded all around it is one solid block, and stops being that with the first seam cut open.
        bool whole = skin == BlockSkin.Whole && move.Step.Side == BuildSide.Weld;
        _blocks.Swap(ent, place.Cell, whole ? move.Step.To : move.Step.From, whole ? (ushort)0 : skin.Value);
    }

    /// <summary>Welds a seam, or cuts it open, for every plate that meets there.</summary>
    private void WeldSeam(Entity ent, BlockGrid grid, in BuildPlace place, BuildMove move)
    {
        foreach (var plate in BlockSeams.Around(place.Cell, place.Side, place.Edge))
        {
            var block = grid[plate.Cell];
            string id = grid.IdOf(block);
            if (block.IsEmpty || block.Facing != plate.Facing || id != move.Step.From && id != move.Step.To) continue;
            ushort all = BlockSeams.All(plate.Facing), welds = id == move.Step.To ? all : grid.DetailAt(plate.Cell);
            welds = (ushort)(move.Undo ? welds & ~plate.Along.Bit() : welds | plate.Along.Bit());
            _blocks.Swap(ent, plate.Cell, welds == all ? move.Step.To : move.Step.From, welds == all ? (ushort)0 : welds);
        }
    }

    /// <summary>What flies off a block that breaks lands beside it.</summary>
    [Event]
    public void OnShed(Entity<BlockGridComponent> ent, ref BlockShedEvent ev)
    {
        if (Core.Blocks.Find(ev.Block) is not { } block || !ent.Owner.Has<TransformComponent>()) return;
        var t = ent.Owner.Get<TransformComponent>();
        var at = BlockGridSystem.ToWorld(t, ev.Cell.Center);
        foreach (var (material, count) in block.Sheds) _stock.Give(Entity.Null, material, count, at);
    }

    /// <summary>A step that went wrong takes its own material with it. What was there before stays as it is.</summary>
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
            // Unless the way back says what is left of it.
            if (move.Step.Undo?.Gives == null) _stock.Give(actor, move.To, move.Step.Takes, at);
        }
        else _stock.Make(move.To, at, made =>
        {
            if (!made.Has<ItemComponent>())
            {
                // Something that stands there faces whoever made it, and stays the way it was put.
                Vector3 to = (Shoulders(actor, Rules) - at).ToFloat();
                made.Get<TransformComponent>().Rotation = stood ?? Upright.Facing(CombatMovementSystem.UpOf(actor), to);
            }
            if (!made.Has<BuildPartComponent>()) return;
            ref var part = ref made.Get<BuildPartComponent>();
            (part.Quality, part.Steps) = (before.Quality + (move.Undo ? 0 : quality), before.Steps + (move.Undo ? 0 : 1));
            if (ItemQuality.Average(part.Quality, part.Steps) is var average && average != 0) AddComponent(made, new ItemQualityComponent { Quality = average });
        });
    }

    /// <summary>A new ship, with one empty cell in its middle on the ground.</summary>
    private Entity Begin(in BuildPlace place)
    {
        var ent = Proto.SpawnFromPrototype(Rules.Grid);
        if (!SkeletonHierarchy.IsAlive(ent)) return Entity.Null;
        var turn = Quaternion.CreateFromAxisAngle(Vector3.UnitY, place.Yaw);
        ref var t = ref ent.Get<TransformComponent>();
        t.Position = place.Point - Vector3.Transform(new Vector3(0.5f, 0f, 0.5f), turn).ToDouble();
        t.Rotation = turn;
        t.WorldMatrix = t.LocalMatrix;
        if (ent.Has<BlockAirComponent>())
        {
            ref var air = ref ent.Get<BlockAirComponent>();
            air.OutsidePressure = _spaces.InfoAt(t.Position).AirPressure;
        }
        AddComponent(ent, new BlockGridComponent());
        var made = new BuildMadeEvent(ent, Grid: true);
        RaiseLocalEvent(ref made);
        return ent;
    }

    /// <summary>What was begun on something that is gone is forgotten.</summary>
    [Event]
    public void OnDeleted(ref EntityBeforeDeletedEvent ev)
    {
        var gone = ev.Entity;
        foreach (var key in _begun.Keys.Where(k => k.On == gone).ToList()) _begun.Remove(key);
    }
}
