using Arch.Core.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Gravity;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Components.Networking;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Machines;

namespace Asswipe.Shared.Systems.Gravity;

/// <summary>
/// Gives a machine with a powered <see cref="GravityPartComponent"/> its gravity, and takes it away when the power stops. Runs where
/// the machines are decided: on the server, or on a client that plays alone.
/// </summary>
public sealed class GravityMachineSystem : EntitySystem
{
    /// <summary>A lever moves a little all the time. Smaller changes (g) than this aren't worth telling everyone.</summary>
    private const float Step = 0.01f;

    private static readonly QueryDescription Parts = new QueryDescription().WithAll<GravityPartComponent, MachineIndicatorComponent>();
    private static readonly QueryDescription Machines = new QueryDescription().WithAll<GravityMachineComponent>();

    private readonly Dictionary<Entity, GravityBoxComponent> _wanted = new();
    private readonly List<Entity> _stopped = [];

    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;
    public override int Order => 11; // after the boards

    public override void Update(float deltaTime)
    {
        _wanted.Clear();
        Core.World.Query(in Parts, (Entity e, ref GravityPartComponent part, ref MachineIndicatorComponent fitted) =>
        {
            float level = PartPower.Of(e, out var host);
            if (host == Entity.Null || level < fitted.Threshold || !host.Has<TransformComponent>() || !Core.IsServer && host.Has<ReplicatedTag>()) return;
            _wanted.TryAdd(host, new GravityBoxComponent { Size = part.Size, Offset = part.Offset, Strength = part.Strength * MathF.Min(1f, level) });
        });

        _stopped.Clear();
        Core.World.Query(in Machines, (Entity e) => { if (!_wanted.ContainsKey(e)) _stopped.Add(e); });
        foreach (var e in _stopped)
        {
            RemoveComponent<GravityBoxComponent>(e);
            RemoveComponent<GravityMachineComponent>(e);
        }
        foreach (var (host, box) in _wanted) Set(host, box);
    }

    private void Set(Entity host, in GravityBoxComponent box)
    {
        if (!host.Has<GravityMachineComponent>())
        {
            if (host.Has<GravityBoxComponent>()) return; // its own
            AddComponent(host, new GravityMachineComponent());
            AddComponent(host, box);
            return;
        }
        ref var now = ref host.Get<GravityBoxComponent>();
        if (now.Size == box.Size && now.Offset == box.Offset && MathF.Abs(now.Strength - box.Strength) < Step) return;
        now = box;
        DirtyReliable<GravityBoxComponent>(host);
    }
}
