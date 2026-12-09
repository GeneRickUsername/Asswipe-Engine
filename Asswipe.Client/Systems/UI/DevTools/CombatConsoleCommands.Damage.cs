using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.Body;
using Asswipe.Client.Systems.Combat;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Physics;
using Asswipe.Shared.Prototypes.Combat;

namespace Asswipe.Client.Systems.UI.DevTools;

public sealed partial class CombatConsoleCommands
{
    [Dependency] private DamageSystem _damage = default!;
    [Dependency] private BodySystem _body = default!;
    [Dependency] private NerveSystem _nerves = default!;
    [Dependency] private CirculationSystem _circulation = default!;

    partial void RegisterMoreCommands()
    {
        _console.Commands.Register("shoot", "shoot <entity|player|rig> <ammo id> [bone] [from front|back|left|right|above] [velocity]",
            "Fire a round at a bone through the shared damage model (armor, penetration, organs, reaction).", Shoot);
        _console.Commands.Register("strike", "strike <entity|player|rig> <bone> <Sword|Axe|Mace|Sledgehammer|Punch|Kick|ThrownKnife|ThrownRock> [front|back|left|right|above]",
            "Melee or thrown hit on a bone through the shared damage model.", Strike);
        _console.Commands.Register("health", "health <entity|player|rig> [restore]", "Show (or restore) the body (alive or dead, blood, organs) and armor integrity.", Health);
    }

    private static Vector3 FromSide(Entity rig, string side)
    {
        var rot = BoneColliderMath.ExtractRotation(SkeletonHierarchy.ComputeWorldMatrix(rig));
        Vector3 travel = side switch
        {
            "back" => Vector3.UnitZ,
            "left" => -Vector3.UnitX,
            "right" => Vector3.UnitX,
            "above" => -Vector3.UnitY,
            _ => -Vector3.UnitZ
        };
        return Vector3.Normalize(Vector3.Transform(travel, rot));
    }

    private void Shoot(ConsoleContext ctx)
    {
        if (!TryGetTarget(ctx, 0, out var rig)) return;
        if (ctx.Args.Length < 2) { ctx.Error("Usage: shoot <entity> <ammo id> [bone] [side] [velocity]"); return; }
        var ammo = Proto.TryIndex<AmmoPrototype>(ctx.Args[1]);
        if (ammo == null)
        {
            ctx.Error($"Unknown ammo '{ctx.Args[1]}'. Known: {string.Join(", ", Proto.EnumeratePrototypes<AmmoPrototype>().Select(a => a.ID))}");
            return;
        }
        string bone = ctx.Args.Length > 2 ? ctx.Args[2] : "chest";
        Vector3 dir = FromSide(rig, ctx.Args.Length > 3 ? ctx.Args[3] : "front");
        if (!_damage.TryGetColliderPose(rig, bone, out var pose, out _)) { ctx.Error($"#{rig.Id} has no collider on '{bone}'."); return; }
        var target = pose.Center;
        var hits = _damage.Fire(target - (dir * 20f).ToDouble(), dir, ammo.ToInput(ParseFloat(ctx, 4, 0f)), maxDistance: 40f);
        if (hits.Count == 0) { ctx.Error("Missed (no collider on the line)."); return; }
        foreach (var h in hits)
            ctx.Success($"#{h.Hit.Target.Id} {h.Hit.Bone} ({h.Hit.Collider.Zone}): {h.Result}{(h.Lethal ? "  LETHAL" : "")}");
    }

    private void Strike(ConsoleContext ctx)
    {
        if (!TryGetTarget(ctx, 0, out var rig)) return;
        if (ctx.Args.Length < 3 || !DamagePresets.TryGet(ctx.Args[2], out var input))
        {
            ctx.Error($"Usage: strike <entity> <bone> <{string.Join("|", DamagePresets.Melee.Select(m => m.Name))}> [side]");
            return;
        }
        if (!_damage.Strike(rig, ctx.Args[1], input, FromSide(rig, ctx.Args.Length > 3 ? ctx.Args[3] : "front"), out var hit))
        {
            ctx.Error($"#{rig.Id} has no collider on '{ctx.Args[1]}'.");
            return;
        }
        ctx.Success($"#{rig.Id} {hit.Hit.Bone} ({hit.Hit.Collider.Zone}): {hit.Result}{(hit.Lethal ? "  LETHAL" : "")}");
    }

    private void Health(ConsoleContext ctx)
    {
        if (!TryGetTarget(ctx, 0, out var rig)) return;
        if (ctx.Args.Length > 1 && ctx.Args[1] == "restore")
        {
            _damage.Restore(rig);
            _body.Restore(rig);
            _nerves.Restore(rig);
            _circulation.Restore(rig);
            _reactions.Revive(rig);
        }
        // No hit points: the body's state is alive or dead, blood, consciousness and its organs ("body <who>" has the rest).
        string state = rig.Has<DeadComponent>() ? $"DEAD ({rig.Get<DeadComponent>().Cause})" : "alive";
        string blood = rig.Has<CirculationComponent>() ? $", blood {rig.Get<CirculationComponent>().Blood:0.00}/{rig.Get<CirculationComponent>().MaxBlood:0.0} L" : string.Empty;
        string conscious = rig.Has<NerveComponent>() ? $", conscious {rig.Get<NerveComponent>().Consciousness:0.00}" : string.Empty;
        string organs = string.Join(" ", _body.Organs(rig).Where(SkeletonHierarchy.IsAlive)
            .Select(o => o.Get<OrganComponent>()).Select(o => $"{o.Id} {o.Health:0}/{o.MaxHealth:0}"));
        string armor = rig.Has<ArmorComponent>() && rig.Get<ArmorComponent>().Integrity is { } integ
            ? string.Join(" ", integ.Select(x => $"{x * 100f:0}%")) : "untouched";
        ctx.Success($"#{rig.Id} {state}{blood}{conscious}, organs {(organs.Length == 0 ? "none" : organs)}, plates {armor}");
    }
}
