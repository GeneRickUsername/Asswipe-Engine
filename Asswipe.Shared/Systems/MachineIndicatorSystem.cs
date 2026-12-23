using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Graphics;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Maps;
using Asswipe.Shared.Machines;

namespace Asswipe.Shared.Systems;

/// <summary>Shows each machine's <see cref="MachineIndicatorStateComponent"/> on its lamps and needles.</summary>
public sealed class MachineIndicatorSystem : EntitySystem
{
    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;
    public override int Order => 11; // after MachineBoardSystem

    private static readonly QueryDescription Indicators = new QueryDescription().WithAll<MachineIndicatorComponent, TransformComponent>();
    private readonly List<Entity> _scratch = new();

    public override void RegisterSystem() { }

    public override void Update(float deltaTime)
    {
        _scratch.Clear();
        Core.World.Query(in Indicators, (Entity e) => _scratch.Add(e));
        foreach (var e in _scratch)
        {
            ref var ind = ref e.Get<MachineIndicatorComponent>();
            var machine = ind.Machine;
            if (machine == Entity.Null || !machine.IsAlive() || !machine.Has<TransformComponent>()) continue;

            float level = 0f;
            if (machine.Has<MachineIndicatorStateComponent>())
            {
                var levels = machine.Get<MachineIndicatorStateComponent>().Levels;
                if (levels != null && ind.Index < levels.Count) level = levels[ind.Index];
            }

            var turn = Quaternion.Identity;
            if (ind.Kind == IndicatorKind.Needle)
            {
                Swing(ref ind, level, deltaTime);
                var axis = ind.Axis.LengthSquared() > 1e-8f ? Vector3.Normalize(ind.Axis) : Vector3.UnitZ;
                turn = Quaternion.CreateFromAxisAngle(axis, ind.Angle * MathF.PI / 180f);
            }

            var at = machine.Get<TransformComponent>();
            var t = e.Get<TransformComponent>();
            t.Position = MachineControlGeometry.ToWorld(in at, ind.Pivot + Vector3.Transform(ind.Offset, turn)).ToDouble();
            t.Rotation = Quaternion.Normalize(Quaternion.Concatenate(Quaternion.Concatenate(MapMath.Euler(ind.MountDegrees), turn), at.Rotation));
            t.WorldMatrix = t.LocalMatrix;
            e.Get<TransformComponent>() = t;

            byte shown = (byte)(level >= ind.Threshold ? 2 : 1);
            if (ind.Kind == IndicatorKind.Lamp && shown != ind.Shown && e.Has<MaterialComponent>())
            {
                var slots = e.Get<MaterialComponent>().Slots;
                if (slots is { Count: > 0 })
                {
                    var slot = slots[0];
                    slot.ColorA = slot.ColorB = slot.ColorC = shown == 2 ? ind.OnColor : ind.OffColor;
                    slot.Glow = shown == 2 ? ind.Glow : 0f;
                    slots[0] = slot;
                }
                ind.Shown = shown;
            }
        }
    }

    /// <summary>The needle is sprung toward its level's angle, so it swings and settles.</summary>
    private static void Swing(ref MachineIndicatorComponent ind, float level, float dt)
    {
        float span = ind.MaxLevel - ind.MinLevel;
        float f = span > 0f ? Math.Clamp((level - ind.MinLevel) / span, 0f, 1f) : 0f;
        float target = ind.MinAngle + (ind.MaxAngle - ind.MinAngle) * f;
        int steps = Math.Clamp((int)MathF.Ceiling(dt / (1f / 120f)), 1, 8);
        float h = MathF.Min(dt, 8f / 120f) / steps;
        for (int i = 0; i < steps; i++)
        {
            ind.Velocity += (ind.Spring * (target - ind.Angle) - ind.Damping * ind.Velocity) * h;
            ind.Angle += ind.Velocity * h;
        }
    }
}
