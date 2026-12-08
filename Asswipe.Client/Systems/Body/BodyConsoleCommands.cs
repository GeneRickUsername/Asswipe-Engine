using System.Text;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.Combat;
using Asswipe.Client.Systems.UI.DevTools;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Engine;

namespace Asswipe.Client.Systems.Body;

/// <summary>
/// <c>body &lt;entity|player|rig&gt; [status|ragdoll [seconds]|pain &lt;amount&gt;|organ &lt;id&gt; &lt;damage&gt;|heal]</c>:
/// organs, pain, consciousness and blood of a character; ragdoll it on demand; hurt or heal it.
/// </summary>
public sealed class BodyConsoleCommands : EntitySystem
{
    [Dependency] private DevConsoleSystem _console = default!;
    [Dependency] private CombatConsoleCommands _combat = default!;
    [Dependency] private BodySystem _body = default!;
    [Dependency] private NerveSystem _nerves = default!;
    [Dependency] private CirculationSystem _circulation = default!;
    [Dependency] private HitReactionSystem _reactions = default!;
    [Dependency] private DamageSystem _damage = default!;

    public override void RegisterSystem()
    {
        _console.Commands.Register("body", "body <entity|player|rig> [status|ragdoll [seconds]|pain <amount>|organ <id> <damage>|heal]",
            "Organs, pain, consciousness and blood of a character; ragdoll it on demand, hurt an organ, or heal it.", Body);
    }

    private void Body(ConsoleContext ctx)
    {
        if (!_combat.TryGetTarget(ctx, 0, out var rig)) return;
        string verb = ctx.Args.Length > 1 ? ctx.Args[1].ToLowerInvariant() : "status";
        switch (verb)
        {
            case "ragdoll":
                float seconds = CombatConsoleCommands.ParseFloat(ctx, 2, 3f);
                if (_nerves.RequestRagdoll(rig, seconds)) ctx.Success($"#{rig.Id} drops for {seconds:0.#} s, then gets up.");
                else ctx.Error("Could not ragdoll (no Ragdoll component?).");
                return;
            case "pain":
                if (!rig.Has<NerveComponent>()) { ctx.Error("No Nerve component."); return; }
                rig.Get<NerveComponent>().Pain += CombatConsoleCommands.ParseFloat(ctx, 2, 30f);
                ctx.Success($"Pain {rig.Get<NerveComponent>().Pain:0}.");
                return;
            case "organ":
                if (ctx.Args.Length < 3) { ctx.Error("body <who> organ <id> <damage>"); return; }
                foreach (var o in _body.Organs(rig))
                    if (SkeletonHierarchy.IsAlive(o) && string.Equals(o.Get<OrganComponent>().Id, ctx.Args[2], StringComparison.OrdinalIgnoreCase))
                    {
                        float dealt = _body.DamageOrgan(rig, o, CombatConsoleCommands.ParseFloat(ctx, 3, 10f));
                        ctx.Success($"{ctx.Args[2]} took {dealt:0.#}, {o.Get<OrganComponent>().Health:0.#} left.");
                        return;
                    }
                ctx.Error($"No organ '{ctx.Args[2]}'.");
                return;
            case "heal":
                _damage.Restore(rig);
                _body.Restore(rig);
                _nerves.Restore(rig);
                _circulation.Restore(rig);
                _reactions.Revive(rig);
                ctx.Success($"#{rig.Id} healed.");
                return;
        }

        var sb = new StringBuilder();
        if (rig.Has<HealthComponent>()) sb.Append($"health {rig.Get<HealthComponent>().Current:0}/{rig.Get<HealthComponent>().Max:0}  ");
        if (rig.Has<NerveComponent>())
        {
            var n = rig.Get<NerveComponent>();
            sb.Append($"pain {n.Pain:0}  conscious {n.Consciousness:0.00}  daze {n.Daze:0.00}  {(n.Down ? n.Collapsed ? "collapsed" : "down" : "up")}  clutch {n.Clutch} {n.ClutchWeight:0.00}\n");
        }
        if (rig.Has<CirculationComponent>())
        {
            var c = rig.Get<CirculationComponent>();
            sb.Append($"blood {c.Blood:0.00}/{c.MaxBlood:0.0} L  bleeding {c.Bleeding * 60f:0.00} L/min  oxygen {c.Oxygen:0.00}  heart {c.HeartRate:0} bpm\n");
        }
        foreach (var o in _body.Organs(rig))
        {
            if (!SkeletonHierarchy.IsAlive(o)) continue;
            var c = o.Get<OrganComponent>();
            sb.Append($"  {c.Id,-8} {c.Kind,-7} on {c.Bone,-8} {c.Health,5:0.#}/{c.MaxHealth:0}{(c.Destroyed ? "  DESTROYED" : "")}\n");
        }
        ctx.Success(sb.Length == 0 ? "No body data." : sb.ToString().TrimEnd());
    }
}
