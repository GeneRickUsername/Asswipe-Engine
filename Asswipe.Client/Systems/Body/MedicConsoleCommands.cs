using Asswipe.Client.Services;
using Asswipe.Client.Systems.Combat;
using Asswipe.Client.Systems.UI.DevTools;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components.Skills;
using Asswipe.Shared.Data.Body;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Systems.Body;
using Asswipe.Shared.Systems.Skills;
using Arch.Core.Extensions;

namespace Asswipe.Client.Systems.Body;

/// <summary><c>medic &lt;who&gt; [branch|mastery &lt;0..100&gt;]</c>: how good a medic someone is, and what they specialize in.</summary>
public sealed class MedicConsoleCommands : EntitySystem
{
    [Dependency] private DevConsoleSystem _console = default!;
    [Dependency] private CombatConsoleCommands _combat = default!;
    [Dependency] private SurgerySystem _surgery = default!;
    [Dependency] private SkillWorkSystem _skill = default!;
    [Dependency] private ClientNetworkManager _network = default!;

    private const string Usage = "medic <who> [WoundCare|Bones|Organs|Limbs|mastery <0..100>]";

    public override void RegisterSystem() => _console.Commands.Register("medic", Usage, "How good a medic someone is; spends a specialization point, or sets their mastery.", Run);

    private void Run(ConsoleContext ctx)
    {
        if (ctx.Args.Length < 1) { ctx.Error(Usage); return; }
        if (!_combat.TryGetTarget(ctx, 0, out var who)) return;
        if (ctx.Args.Length > 1)
        {
            if (_network.IsConnected) { ctx.Error("This only works in single player."); return; }
            if (ctx.Args[1] == "mastery" && ctx.Args.Length > 2 && int.TryParse(ctx.Args[2], out int mastery)) _skill.SetMastery(who, _surgery.Workmanship, mastery);
            else if (!Enum.TryParse<MedicBranch>(ctx.Args[1], ignoreCase: true, out var branch) || !Enum.IsDefined(branch)) { ctx.Error(Usage); return; }
            else if (!_surgery.Specialize(who, branch)) { ctx.Error("No points left, or that branch is full."); return; }
        }
        int now = SkillWorkSystem.MasteryOf(who, _surgery.Workmanship);
        var points = who.Has<MedicComponent>() ? who.Get<MedicComponent>() : new MedicComponent();
        ctx.Print($"{SkillRules.LevelOf(now)}, mastery {now}. {string.Join(", ", Enum.GetValues<MedicBranch>().Select(b => $"{b} {points.In(b)}"))}. Points left: {_surgery.PointsLeft(who)}.");
    }
}
