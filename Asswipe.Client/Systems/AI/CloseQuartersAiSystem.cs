using Arch.Core.Extensions;
using Asswipe.Client.Systems.Combat;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.AI;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Combat;

namespace Asswipe.Client.Systems.AI;

/// <summary>
/// What a brain does once weapons or bodies are locked together: pushes, winds, strikes with a free limb, leaves or grabs in a
/// bind, and breaks free when held. It writes the intents the player's keys do. Runs after AiSystem (-73).
/// </summary>
public sealed class CloseQuartersAiSystem : EntitySystem
{
    [Dependency] private AiSystem _ai = default!;
    [Dependency] private GripSystem _grips = default!;

    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -72;

    private static readonly QueryDescription Brains = new QueryDescription().WithAll<AiComponent, CombatActionComponent, ClinchComponent, TransformComponent>().WithNone<PossessedComponent>();
    private readonly List<Entity> _brains = new();
    private readonly Random _random = new(4321);

    public override void Update(float deltaTime)
    {
        if (!_ai.Active) return;
        _brains.Clear();
        Core.World.Query(in Brains, (Entity e, ref AiComponent ai) => { if (!ai.DrawOnly) _brains.Add(e); });
        foreach (var e in _brains)
        {
            if (!e.Has<CloseQuartersAiComponent>()) AddComponent(e, new CloseQuartersAiComponent());
            ref var mind = ref e.Get<CloseQuartersAiComponent>();
            mind.ThinkLeft -= deltaTime;
            if (mind.ThinkLeft > 0f) continue;
            mind.ThinkLeft = mind.ThinkTime;
            Think(e, mind);
        }
    }

    private void Think(Entity e, in CloseQuartersAiComponent mind)
    {
        ref var intent = ref e.Get<CombatActionComponent>().Intent;
        float roll = _random.NextSingle();
        if (_grips.GripsOn(e).Any() && roll < mind.Struggle)
        {
            (intent.Grab, intent.Attack, intent.Direction) = (true, false, MoveDirection.Back);
            return;
        }
        if (BindSystem.IsBound(e))
        {
            Bound(ref intent, mind, e.Get<BindComponent>().Control, _random.NextSingle());
            return;
        }
        var target = e.Get<AiComponent>().Target;
        if (ClinchSystem.InClinch(e) || !CloseQuarters.Able(target) || !target.Has<TransformComponent>()) return;
        if (CloseQuarters.Distance(e, target) < mind.OpenGrabDistance && roll < mind.OpenGrab) (intent.Grab, intent.Direction) = (true, MoveDirection.Neutral);
    }

    private void Bound(ref CombatActionIntent intent, in CloseQuartersAiComponent mind, float control, float roll)
    {
        intent.Attack = false;
        if (control < -mind.LeaveAt) { (intent.Attack, intent.Direction) = (true, MoveDirection.Back); return; }
        if ((roll -= mind.Push) < 0f) (intent.Attack, intent.Direction) = (true, MoveDirection.Forward);
        else if ((roll -= mind.Wind) < 0f) (intent.Attack, intent.Direction) = (true, _random.Next(2) == 0 ? MoveDirection.Left : MoveDirection.Right);
        else if ((roll -= mind.Strike) < 0f) (intent.Attack, intent.Direction) = (true, MoveDirection.Neutral);
        else if (roll - mind.Grab < 0f) (intent.Grab, intent.Direction) = (true, MoveDirection.Neutral);
    }
}
