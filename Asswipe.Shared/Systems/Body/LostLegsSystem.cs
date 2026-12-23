using Arch.Core.Extensions;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Engine;

namespace Asswipe.Shared.Systems.Body;

/// <summary>Sees who has one leg left or none, and eases them into hopping or crawling, and back.</summary>
public sealed class LostLegsSystem : EntitySystem
{
    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -73; // after the limbs of last frame, before the balance and the movement

    /// <summary>Seconds it takes to go over.</summary>
    public float Seconds { get; set; } = 0.4f;

    private static readonly QueryDescription Bodies = new QueryDescription().WithAll<LimbConditionComponent, CombatMovementComponent>();
    private readonly List<Entity> _scratch = [];

    public override void Update(float deltaTime)
    {
        _scratch.Clear();
        Core.World.Query(in Bodies, (Entity e) => { if (e.Has<LostLegsComponent>() || LegsComponent.Standing(e).Count < 2) _scratch.Add(e); });
        foreach (var body in _scratch)
        {
            var legs = LegsComponent.Standing(body);
            if (!body.Has<LostLegsComponent>()) AddComponent(body, new LostLegsComponent());
            ref var lost = ref body.Get<LostLegsComponent>();
            float step = deltaTime / MathF.Max(0.01f, Seconds);
            lost.Hop = Toward(lost.Hop, legs.Count == 1, step);
            lost.Crawl = Toward(lost.Crawl, legs.Count == 0, step);
            if (legs.Count < 2) lost.Foot = legs.Count == 1 ? legs[0].Foot : string.Empty;
            else if (lost.Any <= 0f) RemoveComponent<LostLegsComponent>(body);
        }
    }

    private static float Toward(float value, bool on, float step) => Math.Clamp(value + (on ? step : -step), 0f, 1f);
}
