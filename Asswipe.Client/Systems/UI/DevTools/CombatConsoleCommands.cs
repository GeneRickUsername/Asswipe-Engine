using System.Globalization;
using Arch.Core.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Physics;
using Asswipe.Shared.Engine;
using Asswipe.Systems.Physics;

namespace Asswipe.Client.Systems.UI.DevTools;

/// <summary>
/// Console commands for ragdolls (and, in later layers, hits, armor and combat). Entity arguments take an id (<c>#12</c>)
/// or <c>player</c> / <c>rig</c> for the first player / first ragdoll-capable entity.
/// </summary>
public sealed partial class CombatConsoleCommands : EntitySystem
{
    [Dependency] private DevConsoleSystem _console = default!;
    [Dependency] private RagdollSystem _ragdolls = default!;

    public override void RegisterSystem()
    {
        _console.Commands.Register("ragdoll", "ragdoll <entity|player|rig> <limp|active [muscle]|partial <bone> [depth] [seconds]|off|status>",
            "Switch a rig between animation, partial, active and limp ragdoll.", Ragdoll);
        RegisterMoreCommands();
    }

    partial void RegisterMoreCommands();

    public bool TryGetTarget(ConsoleContext ctx, int index, out Entity entity)
    {
        entity = Entity.Null;
        if (index < ctx.Args.Length && (ctx.Args[index] == "player" || ctx.Args[index] == "rig"))
        {
            bool player = ctx.Args[index] == "player";
            Entity found = Entity.Null;
            var query = player ? new QueryDescription().WithAll<PlayerComponent>() : new QueryDescription().WithAll<RagdollComponent>();
            Core.World.Query(in query, (Entity e) => { if (found == Entity.Null) found = e; });
            if (found == Entity.Null) { ctx.Error(player ? "No entity has a Player component." : "No entity has a Ragdoll component."); return false; }
            entity = found;
            return true;
        }
        return _console.TryGetEntityArg(ctx, index, out entity);
    }

    public static float ParseFloat(ConsoleContext ctx, int index, float fallback) =>
        index < ctx.Args.Length && float.TryParse(ctx.Args[index], NumberStyles.Float, CultureInfo.InvariantCulture, out float v) ? v : fallback;

    private void Ragdoll(ConsoleContext ctx)
    {
        if (!TryGetTarget(ctx, 0, out var rig)) return;
        if (!rig.Has<RagdollComponent>()) { ctx.Error($"#{rig.Id} has no Ragdoll component (add one with a profile id)."); return; }
        string mode = ctx.Args.Length > 1 ? ctx.Args[1].ToLowerInvariant() : "status";

        switch (mode)
        {
            case "limp":
                ctx.Success(_ragdolls.EnterLimp(rig) ? $"#{rig.Id} is limp." : "Could not ragdoll.");
                break;
            case "active":
                ctx.Success(_ragdolls.EnterActive(rig, ctx.Args.Length > 2 ? ParseFloat(ctx, 2, 0.6f) : null) ? $"#{rig.Id} is an active ragdoll." : "Could not ragdoll.");
                break;
            case "partial":
                if (ctx.Args.Length < 3) { ctx.Error("Usage: ragdoll <entity> partial <bone> [depth] [seconds]"); return; }
                int bodies = _ragdolls.EnterPartial(rig, ctx.Args[2], (int)ParseFloat(ctx, 3, 2), ParseFloat(ctx, 4, 0.8f));
                if (bodies > 0) ctx.Success($"Partial reaction on '{ctx.Args[2]}' ({bodies} dynamic bodies).");
                else ctx.Error($"No collider chain for '{ctx.Args[2]}' (or the rig is already fully ragdolled).");
                break;
            case "off":
                _ragdolls.ExitRagdoll(rig, ParseFloat(ctx, 2, 0.4f));
                ctx.Success($"#{rig.Id} back to animation.");
                break;
            default:
                var r = rig.Get<RagdollComponent>();
                ctx.Print($"#{rig.Id} profile '{r.Profile}' mode {r.Mode} weight {r.PhysicsWeight:0.00} muscle {r.Muscle:0.00}; {_ragdolls.TotalDynamicBodies} dynamic ragdoll bodies in the world.");
                break;
        }
    }
}
