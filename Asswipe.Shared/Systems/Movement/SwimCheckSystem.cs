using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Networking;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Systems.Items;
using Asswipe.Shared.Systems.Ocean;
using Asswipe.Shared.Systems.Skills;

namespace Asswipe.Shared.Systems.Movement;

/// <summary>
/// Rolls every so often whether a swimmer stays up. Whoever fails goes under until a later roll succeeds. Whoever runs the world
/// rolls, and clients are told. <see cref="SwimMovementSystem"/> does the rest.
/// </summary>
public sealed class SwimCheckSystem : EntitySystem
{
    [Dependency] private SeaSystem _sea = default!;
    [Dependency] private SkillSystem _skills = default!;
    [Dependency] private WeightSystem _weights = default!;
    [Dependency] private SwimMovementSystem _swimming = default!;

    public override ExecutionPhase Phase => ExecutionPhase.Main;
    /// <summary>After CombatMovementSystem.</summary>
    public override int Order => -69;

    private static readonly QueryDescription Swimmers = new QueryDescription().WithAll<SwimmingComponent, CombatMovementComponent, TransformComponent>();
    private readonly List<Entity> _due = [], _out = [];

    public override void Update(float deltaTime)
    {
        if (deltaTime <= 0f) return;
        var rules = _swimming.Rules;
        _due.Clear();
        _out.Clear();
        Core.World.Query(in Swimmers, (Entity e, ref SwimmingComponent swims, ref CombatMovementComponent move) =>
        {
            if (!Core.IsServer && e.Has<NetworkIdComponent>()) return;
            if (move.Mode != MovementMode.Swim) { if (swims.Sinking) _out.Add(e); return; }
            swims.Since += deltaTime;
            if (swims.Since >= (swims.Sinking ? rules.SinkSeconds : rules.CheckSeconds)) _due.Add(e);
        });
        foreach (var body in _out) Set(body, false);
        // After the query, since a roll can add components.
        foreach (var body in _due) Roll(body);
    }

    /// <summary>Rolls now. True when it stays up, or comes up again.</summary>
    public bool Roll(Entity body)
    {
        var rules = _swimming.Rules;
        float waves = _sea.Into(body.Get<TransformComponent>().Position, false) is { } sea ? _sea.WavesOf(sea.Planet).Spectrum.SignificantHeight : 0f;
        int difficulty = (body.Get<SwimmingComponent>().Sinking ? rules.SinkDifficulty : rules.Difficulty)
            + (int)MathF.Round(waves * rules.WaveDifficulty + rules.Burden(_weights.Carried(body), AttributesComponent.StrengthOf(body)));
        bool up = _skills.Check(body, rules.Skill, difficulty);
        Set(body, !up);
        return up;
    }

    private void Set(Entity body, bool sinking)
    {
        ref var swims = ref body.Get<SwimmingComponent>();
        (swims.Sinking, swims.Since) = (sinking, 0f);
        DirtyReliable<SwimmingComponent>(body);
    }
}
