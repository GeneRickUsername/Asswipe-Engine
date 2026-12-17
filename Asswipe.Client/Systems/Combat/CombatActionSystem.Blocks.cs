using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Animation;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Combat;
using Asswipe.Shared.Physics;
using Asswipe.Shared.Prototypes.Combat;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Combat;

/// <summary>
/// Block poses. A weapon's pose graph can hold <see cref="PoseStage.Block"/> nodes: each meets a blow at a height (High, Mid
/// or Low) with a limb (a hand, or a foot for a shin check), and says which way it turns the blow's weapon
/// (<see cref="AttackDefinition.Deflect"/>). When a blow comes in, the defence reads where it will land, takes its band
/// (<see cref="BlockMath.BandOf"/>: under <see cref="LegBlockHeight"/> low, from <see cref="HighBlockHeight"/> high) and
/// picks a block for it the same way a strike is picked (TargetBands.PickRandom: the wanted band, else one band away, else
/// two, one of the fitting blocks drawn from the fighter's shared random so every client picks the same; the blow's own
/// side first). Blocks whose limb is busy are left out. A graph without blocks keeps the plain forearm-or-shin choice.
/// What happens when the blow arrives is the parry (CombatActionSystem.Parry).
/// </summary>
public sealed partial class CombatActionSystem
{
    /// <summary>Height (m above the feet) from which a blow is high (head) for picking a block; under
    /// <see cref="LegBlockHeight"/> it is low.</summary>
    public float HighBlockHeight = 1.4f;
    /// <summary>Last block pose picked (tests, debug): the defender, the node, the band wanted and the band it came from.</summary>
    public (Entity Defender, string Node, AttackHeight Want, AttackHeight Used) LastBlockPick { get; private set; }
    // =========================================================================================================
    // Block poses
    // =========================================================================================================

    /// <summary>Busy-limb bit of a block's limb.</summary>
    private static int LimbBit(AttackLimb limb) => LegLimb(limb)
        ? (LeftLimb(limb) ? BusyLegL : BusyLegR)
        : (LeftLimb(limb) ? BusyArmL : BusyArmR);

    private readonly List<int> _blockScratch = new();

    /// <summary>
    /// The block in <paramref name="w"/>'s graph for a blow in band <paramref name="want"/> coming in on
    /// <paramref name="side"/> (+1 the defender's left), with the limbs in <paramref name="busy"/> unable to block. Picked
    /// the way strikes are (TargetBands.PickRandom): the wanted band, else one band away, else two, one of the fitting
    /// blocks drawn from the fighter's shared random. Blocks on the blow's side are taken first unless only the other side
    /// has one nearer the wanted band; a leg block never takes a high blow. -1 when no block is free.
    /// </summary>
    public int SelectBlock(CombatWeaponPrototype w, AttackHeight want, float side, int busy, ref SharedRandom random, out AttackHeight used)
    {
        _blockScratch.Clear();
        foreach (int i in w.BlockIndices())
        {
            var limb = w.PoseGraph[i].Limb;
            // A shin can't reach up to a blow at the head, whatever the fallback says.
            if ((busy & LimbBit(limb)) == 0 && !(want == AttackHeight.High && LegLimb(limb))) _blockScratch.Add(i);
        }
        bool left = side >= 0f;
        // Which band each side could give, without drawing yet.
        int bestSame = int.MaxValue, bestAny = int.MaxValue;
        foreach (int i in _blockScratch)
        {
            int steps = TargetBands.Steps(w.PoseGraph[i].Height, want);
            bestAny = Math.Min(bestAny, steps);
            if (LeftLimb(w.PoseGraph[i].Limb) == left) bestSame = Math.Min(bestSame, steps);
        }
        if (bestAny == int.MaxValue) { used = want; return -1; }
        bool sameSideOnly = bestSame == bestAny;
        int pick = TargetBands.PickRandom(_blockScratch, i => w.PoseGraph[i].Height,
            sameSideOnly ? i => LeftLimb(w.PoseGraph[i].Limb) == left : null, want, ref random, out used);
        return pick < 0 ? -1 : _blockScratch[pick];
    }

    /// <summary>
    /// Picks how to meet a blow landing <paramref name="height"/> m up on <paramref name="side"/>: the block pose from the
    /// weapon's graph (it sets the limb, its side and whether it is a leg), or without blocks in the graph the forearm or
    /// shin on that side. False when no limb is free.
    /// </summary>
    private bool ChooseBlock(Entity e, ref CombatActionComponent a, float height, float side, int busy, out bool leg, out float limbSide)
    {
        var w = CurrentWeapon(e);
        if (w != null && w.IsPoseGraph && w.HasBlocks)
        {
            var want = BlockMath.BandOf(height, LegBlockHeight, HighBlockHeight);
            EnsureSeed(e, ref a);
            int pick = SelectBlock(w, want, side, busy, ref a.Random, out var used);
            if (pick < 0) { leg = false; limbSide = side; SetBlockPose(ref a, null, -1); return false; }
            var node = w.PoseGraph[pick];
            leg = LegLimb(node.Limb);
            limbSide = LeftLimb(node.Limb) ? 1f : -1f;
            SetBlockPose(ref a, node, pick);
            LastBlockPick = (e, node.Name, want, used);
            return true;
        }
        SetBlockPose(ref a, null, -1);
        leg = height < LegBlockHeight;
        return PickBlockLimb(leg, side, busy, out limbSide);
    }

    private static void SetBlockPose(ref CombatActionComponent a, AttackDefinition? node, int index)
    {
        a.BlockPose = index;
        a.BlockPoseId = node != null && node.Pose.IsValid ? node.Pose.Id : null;
    }

    /// <summary>The block pose a defender is in, if any.</summary>
    private AttackDefinition? BlockNodeOf(Entity e, in CombatActionComponent a)
    {
        if (a.BlockPose < 0) return null;
        var w = CurrentWeapon(e);
        return w != null && a.BlockPose < w.PoseGraph.Count && w.PoseGraph[a.BlockPose].Stage == PoseStage.Block ? w.PoseGraph[a.BlockPose] : null;
    }

    /// <summary>Whether the blow has moved out of what the current block meets: out of the block pose's band, or (without
    /// block poses) from a leg's height to an arm's or back.</summary>
    private bool BlockNeedsRepick(Entity e, in CombatActionComponent a, float height, bool low)
    {
        if (BlockNodeOf(e, a) is { } node)
        {
            var band = BlockMath.BandOf(height, LegBlockHeight, HighBlockHeight);
            // Only when that band has a block of its own (else the pick falls back to the same one again).
            var w = CurrentWeapon(e);
            return node.Height != band && w != null && w.BlockIndices().Any(i => w.PoseGraph[i].Height == band);
        }
        return (a.Defense == AutoDefense.Check) != low;
    }

    /// <summary>Whether the limb of the block pose a defender is in is still free.</summary>
    private bool BlockLimbFree(Entity e, in CombatActionComponent a, int busy) =>
        BlockNodeOf(e, a) is not { } node || (busy & LimbBit(node.Limb)) == 0;
}
