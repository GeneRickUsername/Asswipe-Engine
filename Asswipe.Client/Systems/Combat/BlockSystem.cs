using Arch.Core.Extensions;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Combat;

namespace Asswipe.Client.Systems.Combat;

/// <summary>
/// Block poses. A weapon's pose graph can hold <see cref="PoseStage.Block"/> nodes: each meets a blow at a height (High, Mid
/// or Low) with a limb (a hand, or a foot for a shin check), and says which way it turns the blow's weapon
/// (<see cref="AttackDefinition.Deflect"/>). When a blow comes in, the defence reads where it will land, takes its band
/// (<see cref="BlockMath.BandOf"/>, by the heights in <see cref="BlockConfigComponent"/>) and picks a block for it the same
/// way a strike is picked (TargetBands.PickRandom: the wanted band, else one band away, else two, one of the fitting blocks
/// drawn from the fighter's shared random so every client picks the same; the blow's own side first). Blocks whose limb is
/// busy are left out. A graph without blocks keeps the plain forearm-or-shin choice. What happens when the blow arrives is
/// the parry (ParrySystem).
/// </summary>
public sealed class BlockSystem : EntitySystem
{
    [Dependency] private CombatWeaponrySystem _weaponry = default!;

    public static BlockConfigComponent Config(Entity e) =>
        SkeletonHierarchy.IsAlive(e) && e.Has<BlockConfigComponent>() ? e.Get<BlockConfigComponent>() : new BlockConfigComponent();

    /// <summary>Last block pose picked (tests, debug): the defender, the node, the band wanted and the band it came from.</summary>
    public (Entity Defender, string Node, AttackHeight Want, AttackHeight Used) LastBlockPick { get; private set; }

    /// <summary>Limbs as bits: the left and right arm, the left and right leg.</summary>
    public const int BusyArmL = 1, BusyArmR = 2, BusyLegL = 4, BusyLegR = 8;

    /// <summary>
    /// The limbs a fighter can't block with right now: the arm throwing a punch (or holding a weapon through its swing, both
    /// for a two-handed one), both legs through a kick or knee (one kicks, the other is stood on), and any limb
    /// that is bound, held by an opponent or holding one. The rest are free: a free foot still checks a low blow while the hands are
    /// busy, a free hand still takes a high one while a leg is.
    /// </summary>
    public int BusyLimbs(in CombatActionComponent a, CombatWeaponPrototype? w, Entity? rig = null)
    {
        int busy = 0;
        if (rig is { } taken)
        {
            if (!CombatRules.LimbFree(taken, AttackLimb.HandL)) busy |= BusyArmL;
            if (!CombatRules.LimbFree(taken, AttackLimb.HandR)) busy |= BusyArmR;
            if (!CombatRules.LimbFree(taken, AttackLimb.KneeL)) busy |= BusyLegL;
            if (!CombatRules.LimbFree(taken, AttackLimb.KneeR)) busy |= BusyLegR;
        }
        bool moving = a.State is CombatActionState.Windup or CombatActionState.Active or CombatActionState.Recovery;
        if (moving && (rig is { } fighter ? CombatRules.CurrentAttack(fighter, w, a) : CombatRules.CurrentAttack(w, a)) is { } atk)
        {
            busy |= (rig is { } body ? CombatRules.PhysicalLimb(body, atk.Limb) : atk.Limb) switch
            {
                AttackLimb.HandL or AttackLimb.ElbowL => BusyArmL,
                AttackLimb.HandR or AttackLimb.ElbowR => BusyArmR,
                _ => BusyLegL | BusyLegR,
            };
            if (w != null && w.Kind != WeaponKind.Unarmed && w.Kind != WeaponKind.Shield)
                busy |= w.TwoHanded ? BusyArmL | BusyArmR : rig is { } owner && NaturalWeaponsComponent.WieldsLeft(owner) ? BusyArmL : BusyArmR; // the weapon goes with its hand through the swing
        }
        return busy;
    }

    /// <summary>The limb that blocks a blow (<paramref name="low"/>: a leg, else an arm), on the side it comes in on
    /// (+1 left) or else the other side; false when both are busy.</summary>
    public static bool PickBlockLimb(bool low, float side, int busy, out float limbSide)
    {
        int left = low ? BusyLegL : BusyArmL, right = low ? BusyLegR : BusyArmR;
        bool leftFree = (busy & left) == 0, rightFree = (busy & right) == 0;
        limbSide = side;
        if (side >= 0f ? leftFree : rightFree) return true;
        if (side >= 0f ? rightFree : leftFree) { limbSide = -side; return true; }
        return false;
    }

    // =========================================================================================================
    // Block poses
    // =========================================================================================================

    /// <summary>Busy-limb bit of a block's limb.</summary>
    private static int LimbBit(AttackLimb limb) => CombatActionSystem.LegLimb(limb)
        ? (CombatActionSystem.LeftLimb(limb) ? BusyLegL : BusyLegR)
        : (CombatActionSystem.LeftLimb(limb) ? BusyArmL : BusyArmR);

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
            if ((busy & LimbBit(limb)) == 0 && !(want == AttackHeight.High && CombatActionSystem.LegLimb(limb))) _blockScratch.Add(i);
        }
        bool left = side >= 0f;
        // Which band each side could give, without drawing yet.
        int bestSame = int.MaxValue, bestAny = int.MaxValue;
        foreach (int i in _blockScratch)
        {
            int steps = TargetBands.Steps(w.PoseGraph[i].Height, want);
            bestAny = Math.Min(bestAny, steps);
            if (CombatActionSystem.LeftLimb(w.PoseGraph[i].Limb) == left) bestSame = Math.Min(bestSame, steps);
        }
        if (bestAny == int.MaxValue) { used = want; return -1; }
        bool sameSideOnly = bestSame == bestAny;
        int pick = TargetBands.PickRandom(_blockScratch, i => w.PoseGraph[i].Height,
            sameSideOnly ? i => CombatActionSystem.LeftLimb(w.PoseGraph[i].Limb) == left : null, want, ref random, out used);
        return pick < 0 ? -1 : _blockScratch[pick];
    }

    /// <summary>
    /// Picks how to meet a blow landing <paramref name="height"/> m up on <paramref name="side"/>: the block pose from the
    /// weapon's graph (it sets the limb, its side and whether it is a leg), or without blocks in the graph the forearm or
    /// shin on that side. False when no limb is free.
    /// </summary>
    public bool ChooseBlock(Entity e, ref CombatActionComponent a, float height, float side, int busy, out bool leg, out float limbSide)
    {
        var w = _weaponry.CurrentWeapon(e);
        if (w != null && w.IsPoseGraph && w.HasBlocks)
        {
            var want = BlockMath.BandOf(height, Config(e).LegBlockHeight, Config(e).HighBlockHeight);
            CombatActionSystem.EnsureSeed(e, ref a);
            bool mirror = NaturalWeaponsComponent.LeadsLeft(e);
            int authoredBusy = mirror ? ((busy & (BusyArmL | BusyLegL)) << 1) | ((busy & (BusyArmR | BusyLegR)) >> 1) : busy;
            int pick = SelectBlock(w, want, mirror ? -side : side, authoredBusy, ref a.Random, out var used);
            if (pick < 0) { leg = false; limbSide = side; SetBlockPose(ref a, null, -1); return false; }
            var node = w.PoseGraph[pick];
            leg = CombatActionSystem.LegLimb(node.Limb);
            limbSide = CombatActionSystem.LeftLimb(CombatRules.PhysicalLimb(e, node.Limb)) ? 1f : -1f;
            SetBlockPose(ref a, node, pick);
            LastBlockPick = (e, node.Name, want, used);
            return true;
        }
        SetBlockPose(ref a, null, -1);
        leg = MeetsWithLeg(e, height);
        return PickBlockLimb(leg, side, busy, out limbSide);
    }

    /// <summary>Without block poses: a bare-handed fighter meets a blow this low with a shin, an armed one with its weapon.</summary>
    public bool MeetsWithLeg(Entity e, float height) =>
        height < Config(e).LegBlockHeight && _weaponry.DefenderGuard(e) is null or { Kind: WeaponKind.Unarmed };

    private static void SetBlockPose(ref CombatActionComponent a, AttackDefinition? node, int index)
    {
        a.BlockPose = index;
        a.BlockPoseId = node != null && node.Pose.IsValid ? node.Pose.Id : null;
    }

    /// <summary>The block pose a defender is in, if any.</summary>
    public AttackDefinition? BlockNodeOf(Entity e, in CombatActionComponent a)
    {
        if (a.BlockPose < 0) return null;
        var w = _weaponry.CurrentWeapon(e);
        return w != null && a.BlockPose < w.PoseGraph.Count && w.PoseGraph[a.BlockPose].Stage == PoseStage.Block ? w.PoseGraph[a.BlockPose] : null;
    }

    /// <summary>Whether the blow has moved out of what the current block meets: out of the block pose's band, or (without
    /// block poses) from a leg's height to an arm's or back.</summary>
    public bool BlockNeedsRepick(Entity e, in CombatActionComponent a, float height)
    {
        if (BlockNodeOf(e, a) is { } node)
        {
            var band = BlockMath.BandOf(height, Config(e).LegBlockHeight, Config(e).HighBlockHeight);
            // Only when that band has a block of its own (else the pick falls back to the same one again).
            var w = _weaponry.CurrentWeapon(e);
            return node.Height != band && w != null && w.BlockIndices().Any(i => w.PoseGraph[i].Height == band);
        }
        return (a.Defense == AutoDefense.Check) != MeetsWithLeg(e, height);
    }

    /// <summary>Whether the limb of the block pose a defender is in is still free.</summary>
    public bool BlockLimbFree(Entity e, in CombatActionComponent a, int busy) =>
        BlockNodeOf(e, a) is not { } node || (busy & LimbBit(CombatRules.PhysicalLimb(e, node.Limb))) == 0;
}
