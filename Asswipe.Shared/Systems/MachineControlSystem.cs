using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Machines;
using Asswipe.Shared.Machines;

namespace Asswipe.Shared.Systems;

/// <summary>
/// Steps every <see cref="MachineControlComponent"/> (spring, damping, detents, stops, grab) and raises
/// <see cref="ControlPressedEvent"/> / <see cref="ControlReleasedEvent"/> / <see cref="ControlChangedEvent"/> on the control entity.
/// Runs on the server (authoritative) and on clients (the visual copy); no physics engine involved.
/// </summary>
public sealed class MachineControlSystem : EntitySystem
{
    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;

    private static readonly QueryDescription Controls = new QueryDescription().WithAll<MachineControlComponent>();
    private readonly List<Entity> _scratch = new();

    public override void RegisterSystem() { }

    /// <summary>Moves the control's model to match its value.</summary>
    private static void Pose(Entity e, in MachineControlComponent c)
    {
        if (!c.Machine.IsAlive() || !c.Machine.Has<TransformComponent>() || !e.Has<TransformComponent>()) return;
        var (position, rotation) = MachineControlGeometry.Pose(c.Machine.Get<TransformComponent>(), in c);
        ref var t = ref e.Get<TransformComponent>();
        t.Position = position.ToDouble();
        t.Rotation = rotation;
        t.WorldMatrix = t.LocalMatrix;
    }

    public override void Update(float deltaTime)
    {
        _scratch.Clear();
        Core.World.Query(in Controls, (Entity e) => _scratch.Add(e));
        foreach (var e in _scratch)
        {
            if (!e.IsAlive()) continue;
            ref var c = ref e.Get<MachineControlComponent>();
            MachineJoint.Step(ref c, deltaTime);
            Pose(e, in c);

            int edge = MachineJoint.UpdatePressed(ref c);
            if (edge > 0) { var ev = new ControlPressedEvent { Latched = c.Latching && c.Pressed }; RaiseLocalEvent(e, ref ev); }
            else if (edge < 0) { var ev = new ControlReleasedEvent(); RaiseLocalEvent(e, ref ev); }

            if (c.Kind is not (ControlKind.Button or ControlKind.Switch) && (c.Steps > 1 || c.Detents.Length > 0))
            {
                int step = MachineJoint.StepOf(in c, c.Value);
                if (step != c.StepIndex)
                {
                    int old = c.StepIndex; c.StepIndex = step;
                    var ev = new ControlChangedEvent { Value = c.Value, Step = step, PreviousStep = old };
                    RaiseLocalEvent(e, ref ev);
                }
            }
        }
    }
}
