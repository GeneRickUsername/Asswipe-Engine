using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Inventory;
using Asswipe.Shared.Components.Logistics;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Engine;
using Silk.NET.Maths;

namespace Asswipe.Shared.Systems.Logistics;

/// <summary>
/// Steps PCB-driven <see cref="InteractorArmComponent"/>s: moves the arm's end-effector toward board-commanded
/// coordinates (<c>arm_x</c>, <c>arm_y</c>, <c>arm_z</c>), and executes pick/place, control actuation, or tool/weapon use
/// when <c>actuate</c> &gt;= 0.5 and powered.
/// </summary>
public sealed class InteractorArmSystem : EntitySystem
{
    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;
    public override int Order => 15; // after FactoryLogisticsSystem

    private static readonly QueryDescription Arms = new QueryDescription().WithAll<InteractorArmComponent, TransformComponent>();
    private static readonly QueryDescription FloorItems = new QueryDescription().WithAll<FloorItemComponent, TransformComponent>();
    private static readonly QueryDescription Controls = new QueryDescription().WithAll<MachineControlComponent>();
    private readonly List<Entity> _dirtyScratch = new();

    public override void Update(float deltaTime)
    {
        float dt = Math.Clamp(deltaTime, 0f, 0.1f);
        if (dt <= 0f) return;
        _dirtyScratch.Clear();

        Core.World.Query(in Arms, (Entity e, ref InteractorArmComponent arm, ref TransformComponent t) =>
        {
            if (arm.Cooldown > 0f) arm.Cooldown = MathF.Max(0f, arm.Cooldown - dt);

            bool powered = !arm.RequirePower;
            bool actuate = false;
            Vector3 desiredLocal = arm.RestOffset;

            if (e.Has<BoardComponent>() && e.Get<BoardComponent>().Logic is { } logic)
            {
                if (arm.RequirePower && !string.IsNullOrEmpty(arm.PowerNet))
                    powered = logic.Level(arm.PowerNet) >= 1f;
                if (powered)
                {
                    float ax = logic.Level("arm_x"), ay = logic.Level("arm_y"), az = logic.Level("arm_z");
                    if (MathF.Abs(ax) + MathF.Abs(ay) + MathF.Abs(az) > 1e-3f)
                        desiredLocal = new Vector3(ax, ay, az);
                    actuate = logic.Level("actuate") >= 0.5f;
                }
            }

            if (!powered) return;

            if (desiredLocal.Length() > arm.Reach)
                desiredLocal = Vector3.Normalize(desiredLocal) * arm.Reach;

            Vector3 step = desiredLocal - arm.LocalEndEffector;
            float dist = step.Length();
            float maxStep = arm.MoveSpeed * dt;
            arm.LocalEndEffector = dist <= maxStep ? desiredLocal : arm.LocalEndEffector + (step / dist) * maxStep;

            Vector3D<double> tipWorld = t.Position + Vector3.Transform(arm.LocalEndEffector, t.Rotation).ToDouble();

            // Carry any currently gripped item with the end-effector (clear if item died)
            if (arm.HeldItem != Entity.Null)
            {
                if (!arm.HeldItem.IsAlive() || !arm.HeldItem.Has<TransformComponent>())
                    arm.HeldItem = Entity.Null;
                else
                {
                    ref var it = ref arm.HeldItem.Get<TransformComponent>();
                    it.Position = tipWorld;
                    if (!arm.HeldItem.Has<TransformDirtyComponent>()) _dirtyScratch.Add(arm.HeldItem);
                }
            }

            if (actuate && arm.Cooldown <= 0f)
            {
                arm.Cooldown = 0.25f;
                if (arm.Mode == InteractorMode.PickAndPlace)
                {
                    if (arm.HeldItem == Entity.Null)
                    {
                        Entity found = Entity.Null;
                        double bestD2 = 0.64; // 0.8m grab radius
                        Core.World.Query(in FloorItems, (Entity item, ref TransformComponent it) =>
                        {
                            double d2 = (it.Position - tipWorld).LengthSquared;
                            if (d2 < bestD2) { bestD2 = d2; found = item; }
                        });
                        if (found != Entity.Null) arm.HeldItem = found;
                    }
                    else
                    {
                        arm.HeldItem = Entity.Null;
                    }
                }
                else if (arm.Mode == InteractorMode.OperateControl)
                {
                    Core.World.Query(in Controls, (Entity ctrlEnt, ref MachineControlComponent ctrl) =>
                    {
                        if (ctrl.Machine == Entity.Null || ctrl.Machine == e || !ctrl.Machine.IsAlive() || !ctrl.Machine.Has<TransformComponent>()) return;
                        var mt = ctrl.Machine.Get<TransformComponent>();
                        var handleWorld = mt.Position + Vector3.Transform(ctrl.Handle, mt.Rotation).ToDouble();
                        if ((handleWorld - tipWorld).LengthSquared <= 0.64)
                            ctrl.Target = MathF.Abs(ctrl.Value - ctrl.Max) < MathF.Abs(ctrl.Value - ctrl.Min) ? ctrl.Min : ctrl.Max;
                    });
                }
            }

            if (e.Has<MachineHooksComponent>())
            {
                var gives = e.Get<MachineHooksComponent>().Gives;
                gives["holding"] = arm.HeldItem != Entity.Null ? 1.2f : 0f;
            }
        });
        foreach (var dirty in _dirtyScratch)
            if (dirty.IsAlive() && !dirty.Has<TransformDirtyComponent>())
                AddComponent(dirty, new TransformDirtyComponent());
    }
}
