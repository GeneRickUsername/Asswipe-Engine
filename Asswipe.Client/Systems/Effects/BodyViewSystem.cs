using Arch.Core.Extensions;
using Asswipe.Client.Graphics.Effects;
using Asswipe.Client.Systems.Body;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Graphics;

namespace Asswipe.Client.Systems.Effects;

/// <summary>
/// Shows the player the world as their body has it: what its eyes see, paler with little blood, red at the edges in pain, and next to
/// nothing while it is knocked out or dead.
/// </summary>
public sealed class BodyViewSystem : EntitySystem
{
    [Dependency] private PictureEffectsPass _effects = default!;
    [Dependency] private PlayerSensesSystem _senses = default!;

    private Entity _body = Entity.Null;

    public override ExecutionPhase Phase => ExecutionPhase.Render;
    public override int Order => -3; // before VulkanRenderSystem

    public override void Update(float deltaTime)
    {
        var body = _senses.Body;
        if (body != _body) _effects.Body = BodyView.Clear;
        _body = body;
        if (!body.IsAlive())
        {
            _effects.Body = BodyView.Clear;
            return;
        }
        var rules = Proto.TryIndex<PictureEffectsPrototype>(PictureEffectsPrototype.DefaultId) ?? new PictureEffectsPrototype();
        var before = _effects.Body;
        float pain = PainOf(body, rules);
        _effects.Body = new BodyView(_senses.Sight, BloodLost(body, rules),
            Toward(before.Out, IsOut(body) ? 1f : 0f, deltaTime / MathF.Max(rules.OutTime, 1e-3f)),
            Toward(before.Pain, pain, deltaTime / MathF.Max(pain > before.Pain ? rules.PainComes : rules.PainGoes, 1e-3f)),
            Beat(body));
    }

    private static float Toward(float from, float to, float most) => from + Math.Clamp(to - from, -most, most);

    private static float BloodLost(Entity body, PictureEffectsPrototype rules) => !body.Has<CirculationComponent>() ? 0f
        : Math.Clamp((rules.BloodLowFrom - body.Get<CirculationComponent>().BloodFraction) / MathF.Max(rules.BloodLowFrom - rules.BloodLowTo, 1e-3f), 0f, 1f);

    private static bool IsOut(Entity body) => body.Has<DeadComponent>()
        || body.Has<NerveComponent>() && body.Get<NerveComponent>().Unconscious
        || body.Has<KnockoutComponent>() && body.Get<KnockoutComponent>().State == KnockoutState.Out;

    private static float PainOf(Entity body, PictureEffectsPrototype rules) => body.Has<NerveComponent>() && body.Get<NerveComponent>() is { InPain: true } nerve
        ? float.Lerp(rules.PainAtFirst, 1f, nerve.PainWeakness) : 0f;

    /// <summary>In step with how an open artery spurts (CirculationSystem).</summary>
    private static float Beat(Entity body)
    {
        if (!body.Has<CirculationComponent>() || body.Get<CirculationComponent>() is not { HeartRate: > 1f } blood) return 0f;
        float beat = MathF.Max(0f, MathF.Sin(blood.PulsePhase * MathF.Tau));
        return beat * beat;
    }
}
