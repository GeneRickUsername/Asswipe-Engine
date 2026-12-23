using Asswipe.Client.Services;
using Asswipe.Client.Systems.UI.DevTools;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components.Skills;
using Asswipe.Shared.Data.Building;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Systems.Building;
using Arch.Core.Extensions;

namespace Asswipe.Client.Systems.Building;

/// <summary><c>builder &lt;who&gt; [branch|mastery &lt;0..100&gt;]</c>: how good a builder someone is, and what they specialize in.</summary>
public sealed class BuilderConsoleCommands : EntitySystem
{
    [Dependency] private DevConsoleSystem _console = default!;
    [Dependency] private CombatConsoleCommands _combat = default!;
    [Dependency] private BuildSkillSystem _skill = default!;
    [Dependency] private ClientNetworkManager _network = default!;

    private const string Usage = "builder <who> [Structures|Smithing|Electronics|Plumbing|mastery <0..100>]";

    public override void RegisterSystem() => _console.Commands.Register("builder", Usage, "How good a builder someone is; spends a specialization point, or sets their mastery.", Run);

    private void Run(ConsoleContext ctx)
    {
        if (ctx.Args.Length < 1) { ctx.Error(Usage); return; }
        if (!_combat.TryGetTarget(ctx, 0, out var who)) return;
        if (ctx.Args.Length > 1)
        {
            if (_network.IsConnected) { ctx.Error("This only works in single player."); return; }
            if (ctx.Args[1] == "mastery" && ctx.Args.Length > 2 && int.TryParse(ctx.Args[2], out int mastery))
            {
                if (!who.Has<SkillsComponent>()) AddComponent(who, new SkillsComponent());
                (who.Get<SkillsComponent>().Skills ??= new())[_skill.Rules.Skill] = Math.Clamp(mastery, 0, SkillRules.MaxMastery);
            }
            else if (!Enum.TryParse<BuildBranch>(ctx.Args[1], ignoreCase: true, out var branch) || !Enum.IsDefined(branch)) { ctx.Error(Usage); return; }
            else if (!_skill.Specialize(who, branch)) { ctx.Error("No points left, or that branch is full."); return; }
        }
        int now = _skill.MasteryOf(who);
        var points = who.Has<BuilderComponent>() ? who.Get<BuilderComponent>() : new BuilderComponent();
        ctx.Print($"{SkillRules.LevelOf(now)}, mastery {now}. {string.Join(", ", Enum.GetValues<BuildBranch>().Select(b => $"{b} {points.In(b)}"))}. Points left: {_skill.PointsLeft(who)}.");
    }
}
