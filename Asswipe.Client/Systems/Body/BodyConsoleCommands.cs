using System.Text;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.Combat;
using Asswipe.Client.Systems.UI.DevTools;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Data.Body;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Systems.Body;

namespace Asswipe.Client.Systems.Body;

/// <summary>
/// <c>body &lt;entity|player|rig&gt; [status|ragdoll [seconds]|pain &lt;amount&gt;|organ &lt;id&gt; &lt;damage&gt;|fluids|fluid &lt;container&gt; &lt;fluid&gt; &lt;litres&gt;|heal]</c>:
/// organs, pain, consciousness, blood and fluids of a character; ragdoll it on demand; hurt it, add a fluid, or heal it.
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
    [Dependency] private FluidSystem _fluids = default!;
    [Dependency] private BodyLayerSystem _layers = default!;

    public override void RegisterSystem()
    {
        _console.Commands.Register("body", "body <entity|player|rig> [status|ragdoll [seconds]|pain <amount>|organ <id> <damage>|fluids|fluid <container> <fluid> <litres>|heal]",
            "Organs, pain, consciousness, blood and fluids of a character; ragdoll it on demand, hurt an organ, add a fluid, or heal it.", Body);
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
                {
                    float damage = CombatConsoleCommands.ParseFloat(ctx, 2, 30f);
                    var result = _nerves.RollPain(rig, damage, null);
                    ctx.Success($"{damage:0.#} damage: {result.Outcome}{(result.Outcome == Asswipe.Shared.Combat.PainOutcome.None ? "" : $" for {result.Seconds:0.#} s")} (roll {result.Roll:0.#} against {result.Line:0.#}{(result.Penetrated ? ", penetrated" : "")}).");
                }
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
            case "fluids":
                ctx.Success(FluidReport(rig));
                return;
            case "fluid":
            {
                if (ctx.Args.Length < 4) { ctx.Error("body <who> fluid <container> <fluid> <litres> (negative takes)"); return; }
                if (!rig.Has<FluidContainersComponent>()) { ctx.Error("No FluidContainers component."); return; }
                if (_fluids.Container(rig, ctx.Args[2]) is not { } box) { ctx.Error($"No container '{ctx.Args[2]}'."); return; }
                box.Add(ctx.Args[3], CombatConsoleCommands.ParseFloat(ctx, 4, 0.1f));
                ctx.Success(FluidReport(rig));
                return;
            }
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
        sb.Append(rig.Has<DeadComponent>() ? $"DEAD ({rig.Get<DeadComponent>().Cause})  " : "alive  ");
        if (rig.Has<NerveComponent>())
        {
            var n = rig.Get<NerveComponent>();
            sb.Append($"pain {n.PainLeft:0.#} s  out {n.UnconsciousLeft:0.#} s  daze {n.Daze:0.00}  {(n.Down ? "held down" : "up")}  clutch {n.Clutch} {n.ClutchWeight:0.00}\n");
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
        if (rig.Has<BodyLayersComponent>() && WoundWork.Of(rig) is { } wounds) AddLayers(rig, wounds, sb);
        if (rig.Has<FluidContainersComponent>()) sb.Append(FluidReport(rig)).Append('\n');
        ctx.Success(sb.Length == 0 ? "No body data." : sb.ToString().TrimEnd());
    }

    /// <summary>A line for each bone with hurt layers: what every layer has left.</summary>
    private void AddLayers(Entity rig, WoundList wounds, StringBuilder sb)
    {
        foreach (string bone in wounds.All.Select(w => w.Bone).Distinct())
        {
            if (_layers.PartOf(rig, bone) is not { } part) continue;
            var worn = BodyLayerSystem.Worn(rig, bone, part);
            sb.Append($"  {bone,-12}");
            for (int i = 0; i < worn.Length; i++) sb.Append($" {part.Layers[i].Material} {MathF.Max(0f, part.Layers[i].Integrity - worn[i]):0.#}/{part.Layers[i].Integrity:0}");
            sb.Append('\n');
        }
    }

    /// <summary>One line per fluid container: what it holds, in litres.</summary>
    private static string FluidReport(Entity rig)
    {
        if (!rig.Has<FluidContainersComponent>()) return "No FluidContainers component.";
        var f = rig.Get<FluidContainersComponent>();
        if (f.Live == null) return "Fluids not ticked yet.";
        var sb = new StringBuilder();
        foreach (var c in f.Live)
        {
            sb.Append($"  {c.Id,-12} {c.Volume:0.000}/{c.Capacity:0.##} L:");
            foreach (var (id, litres) in c.Contents.OrderByDescending(kv => kv.Value)) sb.Append($" {id} {litres:0.000}");
            sb.Append('\n');
        }
        return sb.ToString().TrimEnd();
    }
}
