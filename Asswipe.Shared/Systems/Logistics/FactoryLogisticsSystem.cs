using Arch.Core.Extensions;
using Asswipe.Shared.Components.Logistics;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Data.Logistics;
using Asswipe.Shared.Engine;

namespace Asswipe.Shared.Systems.Logistics;

/// <summary>
/// Ticks Factorio-style gap-based <see cref="BeltLaneComponent"/>s in O(1) per lane, runs full-throughput
/// <see cref="BeltLoaderComponent"/> transfers, and crafts recipes in <see cref="FabricatorComponent"/>s.
/// </summary>
public sealed class FactoryLogisticsSystem : EntitySystem
{
    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;
    public override int Order => 14; // after MachineBoardSystem (10)

    private static readonly QueryDescription Lanes = new QueryDescription().WithAll<BeltLaneComponent>();
    private static readonly QueryDescription Loaders = new QueryDescription().WithAll<BeltLoaderComponent>();
    private static readonly QueryDescription Fabricators = new QueryDescription().WithAll<FabricatorComponent>();

    public override void Update(float deltaTime)
    {
        float dt = Math.Clamp(deltaTime, 0f, 0.1f);
        if (dt <= 0f) return;

        // 1. Advance all gap-based lanes in O(1) and hand off to chained downstream lanes
        Core.World.Query(in Lanes, (Entity e, ref BeltLaneComponent bc) =>
        {
            bc.Lane ??= new BeltLane(bc.Length, bc.ItemSpacing);
            bc.Lane.Advance(bc.SpeedMps * dt);
            if (bc.NextLane != Entity.Null && bc.NextLane.IsAlive() && bc.NextLane.Has<BeltLaneComponent>() && bc.Lane.HasFrontItem)
            {
                ref var next = ref bc.NextLane.Get<BeltLaneComponent>();
                next.Lane ??= new BeltLane(next.Length, next.ItemSpacing);
                string peek = bc.Lane.Slots[0].ItemId;
                if (next.Lane.TryInsertAtBack(peek))
                    bc.Lane.TryTakeFromFront(out _);
            }
        });

        // 2. High-throughput Loaders: direct belt <-> fabricator buffer transfer at full lane rate
        Core.World.Query(in Loaders, (Entity e, ref BeltLoaderComponent loader) =>
        {
            if (loader.LaneEntity == Entity.Null || !loader.LaneEntity.IsAlive() || !loader.LaneEntity.Has<BeltLaneComponent>()) return;
            if (loader.TargetMachine == Entity.Null || !loader.TargetMachine.IsAlive() || !loader.TargetMachine.Has<FabricatorComponent>()) return;

            ref var laneComp = ref loader.LaneEntity.Get<BeltLaneComponent>();
            laneComp.Lane ??= new BeltLane(laneComp.Length, laneComp.ItemSpacing);
            ref var fab = ref loader.TargetMachine.Get<FabricatorComponent>();
            fab.InputBuffer ??= new Dictionary<string, int>(StringComparer.Ordinal);
            fab.OutputBuffer ??= new Dictionary<string, int>(StringComparer.Ordinal);

            if (loader.Direction == LoaderDirection.IntoMachine)
            {
                if (laneComp.Lane.HasFrontItem)
                {
                    string item = laneComp.Lane.Slots[0].ItemId;
                    if (string.IsNullOrEmpty(loader.FilterItem) || string.Equals(loader.FilterItem, item, StringComparison.Ordinal))
                    {
                        int have = fab.InputBuffer.GetValueOrDefault(item);
                        if (have < fab.BufferCapacity && laneComp.Lane.TryTakeFromFront(out var taken))
                            fab.InputBuffer[taken] = have + 1;
                    }
                }
            }
            else
            {
                foreach (var kv in fab.OutputBuffer)
                {
                    if (kv.Value <= 0) continue;
                    if (!string.IsNullOrEmpty(loader.FilterItem) && !string.Equals(loader.FilterItem, kv.Key, StringComparison.Ordinal)) continue;
                    if (laneComp.Lane.TryInsertAtBack(kv.Key))
                    {
                        fab.OutputBuffer[kv.Key] = kv.Value - 1;
                        break;
                    }
                }
            }
        });

        // 3. Fabricators: craft recipes when powered and enabled, exposing telemetry to PCB MachineHooks
        Core.World.Query(in Fabricators, (Entity e, ref FabricatorComponent fab) =>
        {
            fab.InputBuffer ??= new Dictionary<string, int>(StringComparer.Ordinal);
            fab.OutputBuffer ??= new Dictionary<string, int>(StringComparer.Ordinal);

            bool powered = !fab.RequirePower;
            bool enabled = true;
            if (e.Has<BoardComponent>() && e.Get<BoardComponent>().Logic is { } logic)
            {
                if (fab.RequirePower && !string.IsNullOrEmpty(fab.PowerNet))
                    powered = logic.Level(fab.PowerNet) >= 1f;
                if (logic.Level("disable") >= 0.5f) enabled = false;
            }

            bool hasInputs = fab.Inputs.Count > 0;
            foreach (var (id, need) in fab.Inputs)
                if (fab.InputBuffer.GetValueOrDefault(id) < need) { hasInputs = false; break; }

            bool hasRoom = true;
            foreach (var (id, qty) in fab.Outputs)
                if (fab.OutputBuffer.GetValueOrDefault(id) + qty > fab.BufferCapacity) { hasRoom = false; break; }

            fab.Running = powered && enabled && hasInputs && hasRoom;
            if (fab.Running)
            {
                fab.Progress += dt / MathF.Max(0.05f, fab.CraftSeconds);
                if (fab.Progress >= 1f)
                {
                    fab.Progress -= 1f;
                    foreach (var (id, need) in fab.Inputs) fab.InputBuffer[id] -= need;
                    foreach (var (id, qty) in fab.Outputs) fab.OutputBuffer[id] = fab.OutputBuffer.GetValueOrDefault(id) + qty;
                }
            }

            if (e.Has<MachineHooksComponent>())
            {
                var gives = e.Get<MachineHooksComponent>().Gives;
                gives["progress"] = fab.Progress;
                gives["running"] = fab.Running ? 1.2f : 0f;
                gives["jammed"] = !hasRoom ? 1.2f : 0f;
            }
        });
    }
}
