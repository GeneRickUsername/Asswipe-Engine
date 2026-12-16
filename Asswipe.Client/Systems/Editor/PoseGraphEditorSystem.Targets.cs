using Asswipe.Client.Engine;
using Asswipe.Client.Systems.Combat;
using Asswipe.Shared.Components;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Prototypes.Combat;

namespace Asswipe.Client.Systems.Editor;

/// <summary>
/// Auto target: every strike in the graph is aimed at the vital spot its posed blow ends nearest. Each strike's character
/// (posed at full strike) is matched against the guard's character, stood in front of it facing it; the nearest vital
/// spot within the strike's sphere of influence (<see cref="CombatActionSystem.AutoTargetRadius"/>) becomes its
/// <c>aim</c>, that spot's band (high, middle, low) its <c>height</c>, and where the posed tip sits off the spot its
/// <c>strikeOffset</c>. In a fight the limb converges on the opponent's spot plus that offset, and a press picks the
/// best-fitting strike of the band it wants (CombatActionSystem.PickMove). Like the connection edits it applies at once
/// and is written to the YAML by Save; Revert puts back the targets as loaded.
/// </summary>
public sealed partial class PoseGraphEditorSystem
{
    [Dependency] private CombatActionSystem _combat = default!;

    /// <summary>Last Auto target run (tests, the status line): each strike and what it found (null: nothing in reach).</summary>
    public IReadOnlyDictionary<string, CombatActionSystem.AutoTargetResult?> LastAutoTarget => _lastAutoTarget;
    private readonly Dictionary<string, CombatActionSystem.AutoTargetResult?> _lastAutoTarget = new(StringComparer.Ordinal);

    /// <summary>Aims every strike of the loaded pose graph (see the type's summary). Returns how many were aimed.</summary>
    public int AutoTargetStrikes()
    {
        _lastAutoTarget.Clear();
        var w = EditableWeapon(out string why);
        if (w == null) { SetStatus(why); return 0; }
        int guard = _graph.Stance;
        Entity reference = guard >= 0 && guard < _actors.Count ? _actors[guard] : Entity.Null;
        if (!SkeletonHierarchy.IsAlive(reference)) { SetStatus("Auto target needs the guard's character on the plane."); return 0; }

        int aimed = 0;
        var parts = new List<string>();
        for (int i = 0; i < _graph.Nodes.Count && i < _actors.Count; i++)
        {
            var node = _graph.Nodes[i].Move;
            if (node is not { Stage: PoseStage.Strike, Kind: MoveKind.Strike } || string.Equals(node.Aim, "None", StringComparison.OrdinalIgnoreCase)) continue;
            if (!SkeletonHierarchy.IsAlive(_actors[i]) || !_combat.AutoTarget(_actors[i], node, reference, out var r))
            {
                _lastAutoTarget[node.Name] = null;
                parts.Add($"{node.Name}: nothing in reach");
                continue;
            }
            _lastAutoTarget[node.Name] = r;
            CombatActionSystem.ApplyAutoTarget(node, r);
            parts.Add($"{node.Name}: {r.Spot} ({r.Band})");
            aimed++;
        }
        if (aimed == 0) { SetStatus(parts.Count == 0 ? "No strikes to aim." : "Auto target: " + string.Join(", ", parts) + "."); return 0; }
        Edited("Auto target: " + string.Join(", ", parts) + ".");
        return aimed;
    }
}
