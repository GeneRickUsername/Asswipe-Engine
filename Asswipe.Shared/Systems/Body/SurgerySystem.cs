using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Skills;
using Asswipe.Shared.Components.Tools;
using Asswipe.Shared.Data.Body;
using Asswipe.Shared.Data.Tools;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Body;
using Asswipe.Shared.Prototypes.Body;
using Asswipe.Shared.Prototypes.Building;
using Asswipe.Shared.Systems.Building;
using Asswipe.Shared.Systems.Skills;
using Asswipe.Shared.Systems.Tools;
using Silk.NET.Maths;

namespace Asswipe.Shared.Systems.Body;

/// <summary>
/// Treating wounds by hand (<see cref="SurgeryStepPrototype"/>). As in building there is no list to pick from: the wound
/// pointed at and the thing in hand decide what is done, and how the wound is now is the only record of it.
/// </summary>
public sealed class SurgerySystem : EntitySystem
{
    [Dependency] private ToolSystem _tools = default!;
    [Dependency] private BuildStockSystem _stock = default!;
    [Dependency] private SkillWorkSystem _skill = default!;
    [Dependency] private WoundSystem _wounds = default!;
    [Dependency] private LimbSystem _limbs = default!;

    public override ExecutionPhase Phase => ExecutionPhase.Main;

    /// <summary>Share (0..1) done of steps that are not finished, by patient, wound (or bone) and step.</summary>
    private readonly Dictionary<(Entity Patient, object On, string Step), float> _begun = new();
    private List<SurgeryStepPrototype>? _steps;
    private SurgeryRulesPrototype? _rules;
    private WorkmanshipPrototype? _work;

    public SurgeryRulesPrototype Rules => _rules ??= Proto.TryIndex<SurgeryRulesPrototype>(SurgeryRulesPrototype.DefaultId) ?? new();
    public WorkmanshipPrototype Workmanship => _work ??= Proto.TryIndex<WorkmanshipPrototype>(Rules.Workmanship) ?? new();
    private IReadOnlyList<SurgeryStepPrototype> Steps => _steps ??= [.. Proto.EnumeratePrototypes<SurgeryStepPrototype>().OrderBy(s => s.ID, StringComparer.Ordinal)];

    // ------------------------------------------------------------------ what can be done

    /// <summary>What someone holding this would do at a point on a patient, or null when nothing fits.</summary>
    public SurgeryAim? Find(Entity actor, Entity held, Entity patient, string bone, Vector3D<double> point, Vector3 normal)
    {
        if (WoundWork.Of(patient) is not { } list) return null;
        var limb = LimbConditionComponent.LimbOf(bone);
        var near = new List<(float Far, Wound Wound)>();
        foreach (var w in list.All)
        {
            // What has no exact spot, like a broken bone, is all over its limb.
            float far = PointOf(patient, w) is { } at ? (float)(at - point).Length : Rules.Near;
            if (w.Bone == bone || far < Rules.Near || !w.HasLocal && limb != null && w.Limb == limb) near.Add((far, w));
        }
        foreach (var (_, wound) in near.OrderBy(n => n.Far).ThenByDescending(n => n.Wound.Damage))
            if (Best(held, step => step.Wounds.Count > 0 && step.Fits(wound) && DirtFits(step, wound, list.Rules) && FitsBody(step, patient, wound.Bone, point, held)) is { } step)
                return new SurgeryAim(patient, wound.Bone, point, normal, wound, step);
        // Nobody opens themselves up.
        bool whole = actor != patient && !list.All.Any(w => w.Bone == bone && w.Layer != WoundLayer.None);
        return Best(held, step => step.Wounds.Count == 0 && step.FitsBone(bone) && (whole || step.Does != SurgeryDeed.CutOpen) && FitsBody(step, patient, bone, point, held)) is { } other
            ? new SurgeryAim(patient, bone, point, normal, null, other) : null;
    }

    /// <summary>Whether the arm, leg or organ there, and the part in hand, are as a step needs them.</summary>
    private static bool FitsBody(SurgeryStepPrototype step, Entity patient, string bone, Vector3D<double> point, Entity held)
    {
        var limb = LimbConditionComponent.LimbOf(bone);
        var socket = limb is { } l ? LimbSystem.Of(patient, l) : null;
        bool isLimb = limb != null, aboutLimb = step.Limb != null || step.Tied != null || step.Does is SurgeryDeed.TieOff or SurgeryDeed.TakeLimb or SurgeryDeed.PutLimb or SurgeryDeed.JoinLimb;
        if (aboutLimb && !isLimb || isLimb && ((step.Limb ?? socket?.State ?? LimbState.On) != (socket?.State ?? LimbState.On) || (step.Tied ?? socket?.Tied ?? false) != (socket?.Tied ?? false) || (step.Machine ?? socket?.Part.Machine ?? false) != (socket?.Part.Machine ?? false))) return false;
        if (step.PutsPart && (!SkeletonHierarchy.IsAlive(held) || !held.Has<BodyPartComponent>())) return false;
        return step.Does switch
        {
            SurgeryDeed.PutLimb => held.Get<BodyPartComponent>().Slot == LimbConditionComponent.SlotOf(limb!.Value),
            SurgeryDeed.Charge when isLimb => socket is { State: LimbState.On, Part.Machine: true } && socket.Part.Charge < socket.Part.MostCharge * FullEnough,
            SurgeryDeed.Repair => socket is { State: not LimbState.Gone, Part.Machine: true } && socket.Part.Health < socket.Part.MaxHealth,
            _ => !NeedsOrgan(step.Does) || OrganAt(patient, bone, point, step.Does, held) != Entity.Null,
        };
    }

    /// <summary>Share of its power under which a machine part can be charged.</summary>
    private const float FullEnough = 0.95f;

    private static bool NeedsOrgan(SurgeryDeed deed) =>
        deed is SurgeryDeed.Mend or SurgeryDeed.TakeOrgan or SurgeryDeed.PutOrgan or SurgeryDeed.JoinOrgan or SurgeryDeed.Charge;

    private static bool OrganFits(in OrganComponent o, SurgeryDeed deed, Entity held) => deed switch
    {
        SurgeryDeed.Mend => o is { Destroyed: false, Machine: false, Loose: false } && o.Health < o.MaxHealth,
        SurgeryDeed.TakeOrgan => !o.Out && OrganSwap.SlotOf(o.Kind) != null,
        SurgeryDeed.PutOrgan => o.Out && held.Get<BodyPartComponent>().Slot == OrganSwap.SlotOf(o.Kind),
        SurgeryDeed.JoinOrgan => o.Loose,
        SurgeryDeed.Charge => o is { Out: false, Machine: true } && o.Charge < o.MostCharge * FullEnough,
        _ => false,
    };

    private static bool DirtFits(SurgeryStepPrototype step, Wound wound, WoundHealingPrototype rules) =>
        step.Does == SurgeryDeed.Clean ? wound.Dirt > 0f : step.Dirty is not { } dirty || dirty == wound.Dirt >= rules.DirtyAt;

    private SurgeryStepPrototype? Best(Entity held, Func<SurgeryStepPrototype, bool> fits)
    {
        SurgeryStepPrototype? best = null;
        int bonus = int.MinValue;
        foreach (var step in Steps)
        {
            if (!fits(step)) continue;
            int suits = 0;
            if (step.Uses.Count > 0 ? !BuildStockSystem.Holds(held, step.Uses) : _tools.Fit(held, step.Needs) is not { Able: true } fit || (suits = fit.Bonus) <= bonus) continue;
            (best, bonus) = (step, suits);
        }
        return best;
    }

    /// <summary>Where a wound is in the world, if it is in one spot.</summary>
    private static Vector3D<double>? PointOf(Entity patient, Wound wound) =>
        wound.HasLocal && SkeletonHierarchy.BoneMap(patient).TryGetValue(wound.Bone, out var bone) && SkeletonHierarchy.IsAlive(bone)
            ? Vector3D.Transform(new Vector3D<double>(wound.Local.X, wound.Local.Y, wound.Local.Z), bone.Get<TransformComponent>().WorldMatrix) : null;

    /// <summary>The organ behind a bone that is nearest to a point, of those that something can be done with.</summary>
    private static Entity OrganAt(Entity patient, string bone, Vector3D<double> point, SurgeryDeed deed, Entity held)
    {
        var nearest = Entity.Null;
        float least = float.MaxValue;
        if (!SkeletonHierarchy.BoneMap(patient).TryGetValue(bone, out var on)) return nearest;
        var world = on.Get<TransformComponent>().WorldMatrix;
        foreach (var organ in BodyFluidSystem.Organs(patient))
        {
            if (!SkeletonHierarchy.IsAlive(organ) || organ.Get<OrganComponent>() is var o && (o.Bone != bone || !OrganFits(o, deed, held))) continue;
            float far = (float)(Vector3D.Transform(new Vector3D<double>(o.Offset.X, o.Offset.Y, o.Offset.Z), world) - point).Length;
            if (far < least) (nearest, least) = (organ, far);
        }
        return nearest;
    }

    // ------------------------------------------------------------------ doing it

    /// <summary>All that counts for a medic on a step, before the roll.</summary>
    public int ChanceOf(Entity actor, Entity held, in SurgeryAim aim)
    {
        var step = aim.Step;
        int other = step.Difficulty + (step.Uses.Count > 0 ? 0 : _tools.Fit(held, step.Needs).Bonus);
        if (Awake(aim.Patient)) other -= Rules.Awake;
        if (actor == aim.Patient) other -= Rules.Self;
        return _skill.ChanceOf(actor, RulesOf(step), step.Workmanship.Length == 0 && actor.Has<MedicComponent>() ? actor.Get<MedicComponent>().In(step.Branch) : 0, other);
    }

    private WorkmanshipPrototype RulesOf(SurgeryStepPrototype step) =>
        step.Workmanship.Length > 0 && Proto.TryIndex<WorkmanshipPrototype>(step.Workmanship) is { } own ? own : Workmanship;

    public static bool Awake(Entity patient) => !patient.Has<DeadComponent>() && !(patient.Has<NerveComponent>() && patient.Get<NerveComponent>().Unconscious);

    public float Begun(in SurgeryAim aim) => _begun.GetValueOrDefault(KeyOf(aim));

    private static (Entity, object, string) KeyOf(in SurgeryAim aim) => (aim.Patient, (object?)aim.Wound ?? aim.Bone, aim.Step.ID);

    /// <summary>Works for a while. Returns the share (0..1) that is done.</summary>
    public float Work(Entity actor, Entity held, in SurgeryAim aim, float seconds)
    {
        var step = aim.Step;
        float takes = MathF.Max(0.05f, step.Uses.Count > 0 ? step.Seconds : _tools.Fit(held, step.Needs).Seconds(step.Seconds, _tools.Rules));
        var key = KeyOf(aim);
        float done = _begun.GetValueOrDefault(key) + seconds / takes;
        if (done < 0.999f) // many small steps don't add up to exactly 1
        {
            if (_begun.Count > 64) _begun.Clear();
            return _begun[key] = done;
        }
        _begun.Remove(key);
        int? went = _skill.Roll(actor, RulesOf(step), ChanceOf(actor, held, aim), step.Difficulty);
        Finish(actor, held, aim, went);
        return 1f;
    }

    /// <summary>A step is over, and went like this (as in <see cref="Data.Building.Workmanship"/>).</summary>
    public void Finish(Entity actor, Entity held, in SurgeryAim aim, int? went)
    {
        var (patient, step, wound) = (aim.Patient, aim.Step, aim.Wound);
        if (step.Pain > 0f && Awake(patient) && patient.Has<NerveComponent>()) patient.Get<NerveComponent>().PendingPain += step.Pain;
        var (local, outward) = LocalOf(aim);
        bool took = false;
        if (went is { } well && step.Wounds.Count == 0 && step.Does != SurgeryDeed.CutOpen || went != null && NeedsOrgan(step.Does)) took = DoPart(actor, held, aim, went ?? 0);
        else if (went is { } done) wound = Do(aim, wound, done, local, outward);
        else if (SocketOf(aim) is { Part.Machine: true }) LimbSystem.Absorb(patient, aim.Bone, step.HarmDamage);
        else
        {
            var harm = _wounds.Make(patient, step.Harm, wound?.Bone ?? aim.Bone, local, outward, step.HarmDamage, 1f);
            if (NeedsOrgan(step.Does)) OrganWork.Wear(OrganAt(patient, aim.Bone, aim.Point, step.Does, held), step.HarmDamage, "surgery");
            wound ??= harm;
        }
        if (step.Uses.Count > 0) _stock.Take(actor, held, step.Uses.First().Value);
        else if (took) _stock.Take(actor, held, 1);
        else if (wound is { Type.Open: true }) Soil(held, patient, wound);
        WoundWork.Sync(patient);
        var ev = new SurgeryDoneEvent(patient, step, wound, went);
        RaiseLocalEvent(actor, ref ev, broadcast: true);
    }

    private Wound? Do(in SurgeryAim aim, Wound? wound, int well, Vector3 local, Vector3 outward)
    {
        var step = aim.Step;
        if (step.Does == SurgeryDeed.CutOpen)
        {
            wound = _wounds.Make(aim.Patient, step.Harm, aim.Bone, local, outward, step.Hurts, step.Bleeds);
            if (wound != null) (wound.Layer, wound.Dirt) = (WoundLayer.Skin, 0f);
            return wound;
        }
        if (wound == null) return null;
        wound.Damage += step.Hurts;
        // Work that went badly is only felt at the end, in how it heals.
        wound.Care = Math.Min(wound.Care, well);
        switch (step.Does)
        {
            case SurgeryDeed.Deeper: wound.Layer = (WoundLayer)Math.Min((int)wound.Layer + 1, (int)WoundLayer.Bone); break;
            case SurgeryDeed.Shallower: wound.Layer = (WoundLayer)Math.Max((int)wound.Layer - 1, (int)WoundLayer.None); break;
            case SurgeryDeed.Clean: (wound.Dirt, wound.Foul) = (0f, 0f); break;
            case SurgeryDeed.Pull: wound.Stuck.Clear(); break;
            case SurgeryDeed.Set: wound.Set = true; break;
            case SurgeryDeed.TakeLimb: TakeLimb(aim, wound); return null;
            case SurgeryDeed.Close:
                (wound.Shut, wound.Layer, wound.Quiet) = (true, WoundLayer.None, 0f);
                wound.Care = wound.Care < 0 ? wound.Care : well;
                StopBleeding(aim.Patient, wound);
                return wound;
        }
        if (step.Bleeds > 0f) _wounds.Bleed(aim.Patient, wound, step.Bleeds);
        return wound;
    }

    private static LimbSocket? SocketOf(in SurgeryAim aim) => LimbConditionComponent.LimbOf(aim.Bone) is { } limb ? LimbSystem.Of(aim.Patient, limb) : null;

    // ------------------------------------------------------------------ parts

    /// <summary>What isn't done to a wound. Returns whether the thing in hand is in the body now.</summary>
    private bool DoPart(Entity actor, Entity held, in SurgeryAim aim, int well)
    {
        var (patient, step) = (aim.Patient, aim.Step);
        if (LimbConditionComponent.LimbOf(aim.Bone) is { } limb && _limbs.Open(patient, limb) is { } socket)
        {
            switch (step.Does)
            {
                case SurgeryDeed.TieOff: socket.Tied = true; break;
                case SurgeryDeed.TakeLimb: TakeLimb(aim, null); break;
                case SurgeryDeed.PutLimb: PutLimb(patient, limb, socket, held); return true;
                case SurgeryDeed.JoinLimb: (socket.State, socket.Tied) = (LimbState.On, false); break;
                case SurgeryDeed.Charge: socket.Part.Charge = socket.Part.MostCharge; break;
                case SurgeryDeed.Repair: socket.Part.Health = MathF.Min(socket.Part.MaxHealth, socket.Part.Health + step.Mends * (well < 0 ? 0.5f : 1f)); break;
            }
            return false;
        }
        var organ = OrganAt(patient, aim.Bone, aim.Point, step.Does, held);
        if (organ == Entity.Null) return false;
        ref var o = ref organ.Get<OrganComponent>();
        switch (step.Does)
        {
            case SurgeryDeed.Mend: o.Health = MathF.Min(o.MaxHealth, o.Health + step.Mends * (well < 0 ? 0.5f : 1f)); break;
            case SurgeryDeed.JoinOrgan: o.Loose = false; break;
            case SurgeryDeed.Charge: o.Charge = o.MostCharge; break;
            case SurgeryDeed.TakeOrgan:
                var part = OrganSwap.TakeOut(organ);
                Drop(part, part.Slot + "Part", aim);
                break;
            case SurgeryDeed.PutOrgan: OrganSwap.PutIn(organ, held.Get<BodyPartComponent>()); return true;
        }
        return false;
    }

    /// <summary>The arm or leg comes off with its wounds. One of flesh leaves a stump, which bleeds unless it is tied off.</summary>
    private void TakeLimb(in SurgeryAim aim, Wound? cut)
    {
        var patient = aim.Patient;
        if (LimbConditionComponent.LimbOf(aim.Bone) is not { } limb || _limbs.Open(patient, limb) is not { } socket || WoundWork.Of(patient) is not { } list) return;
        var part = socket.Part;
        bool flesh = socket.Flesh;
        if (flesh) part.Health = MathF.Max(0f, part.MaxHealth - list.Damage(limb));
        foreach (var w in list.All) if (w.Limb == limb) StopBleeding(patient, w);
        list.Remove(limb);
        socket.State = LimbState.Gone;
        if (flesh && cut != null) _wounds.Make(patient, "Stump", cut.Bone, cut.Local, cut.LocalOut, aim.Step.Hurts, socket.Tied ? 0.1f : 1f);
        socket.Tied = false;
        Drop(part, socket.Slot + "Part", aim);
    }

    private static void PutLimb(Entity patient, Limb limb, LimbSocket socket, Entity held)
    {
        var list = WoundWork.Of(patient)!;
        foreach (var w in list.All) if (w.Limb == limb) StopBleeding(patient, w);
        list.Remove(limb);
        (socket.Part, socket.State, socket.Tied) = (held.Get<BodyPartComponent>(), LimbState.Loose, false);
        // It is as hurt as it was when it came off.
        if (socket.Flesh && socket.Part.Health < socket.Part.MaxHealth) WoundWork.Hurt(patient, "Bruise", limb, socket.Part.MaxHealth - socket.Part.Health);
    }

    private void Drop(BodyPartComponent part, string flesh, in SurgeryAim aim) =>
        _stock.Make(part.Item.Length > 0 ? part.Item : flesh, aim.Point, item =>
        {
            if (item.Has<BodyPartComponent>()) item.Set(part);
            else AddComponent(item, part);
        });

    private static void StopBleeding(Entity patient, Wound wound)
    {
        if (wound.BleedId >= 0 && patient.Has<CirculationComponent>() && patient.Get<CirculationComponent>().Bleeds?.Find(b => b.Id == wound.BleedId) is { } bleed) bleed.Rate = 0f;
        wound.BleedId = -1;
    }

    private static (Vector3 Local, Vector3 Outward) LocalOf(in SurgeryAim aim)
    {
        if (!SkeletonHierarchy.BoneMap(aim.Patient).TryGetValue(aim.Bone, out var bone) || !Matrix4X4.Invert(bone.Get<TransformComponent>().WorldMatrix, out var back)) return (Vector3.Zero, Vector3.UnitY);
        var outward = Vector3D.TransformNormal(new Vector3D<double>(aim.Normal.X, aim.Normal.Y, aim.Normal.Z), back).ToFloat();
        return (Vector3D.Transform(new Vector3D<double>(aim.Point.X, aim.Point.Y, aim.Point.Z), back).ToFloat(), outward.LengthSquared() > 1e-8f ? Vector3.Normalize(outward) : Vector3.UnitY);
    }

    // ------------------------------------------------------------------ dirty tools

    /// <summary>A tool brings its dirt into the wound, and gets dirty there itself.</summary>
    private void Soil(Entity tool, Entity patient, Wound wound)
    {
        if (!SkeletonHierarchy.IsAlive(tool) || BurnsClean(tool)) return;
        var now = new ToolDirtComponent { Dirt = Rules.Bloody, Of = patient };
        if (!tool.Has<ToolDirtComponent>())
        {
            AddComponent(tool, now);
            return;
        }
        var before = tool.Get<ToolDirtComponent>();
        if (before.Of == patient) return;
        wound.Dirt = MathF.Min(1f, wound.Dirt + before.Dirt * Rules.Soils);
        tool.Set(now);
    }

    private bool BurnsClean(Entity tool) => _tools.Of(tool).Ratings.GetValueOrDefault(ToolRating.Heating) >= Rules.CleansAt;

    /// <summary>Cleans a tool with what is in hand: a swab, or a flame. False: it is clean, or that doesn't clean.</summary>
    public bool CleanTool(Entity actor, Entity held, Entity tool)
    {
        if (!SkeletonHierarchy.IsAlive(held) || !SkeletonHierarchy.IsAlive(tool) || !tool.Has<ToolDirtComponent>()) return false;
        if (BuildStockSystem.IdOf(held) == Rules.Cleaner) _stock.Take(actor, held, 1);
        else if (!BurnsClean(held)) return false;
        RemoveComponent<ToolDirtComponent>(tool);
        return true;
    }

    // ------------------------------------------------------------------ specializing

    public int PointsLeft(Entity actor) =>
        Data.Building.Workmanship.PointsEarned(SkillWorkSystem.MasteryOf(actor, Workmanship)) - (actor.Has<MedicComponent>() ? actor.Get<MedicComponent>().Points?.Values.Sum() ?? 0 : 0);

    /// <summary>Spends a point on a branch. False: none left, or the branch is full.</summary>
    public bool Specialize(Entity actor, MedicBranch branch)
    {
        var medic = actor.Has<MedicComponent>() ? actor.Get<MedicComponent>() : new MedicComponent();
        if (PointsLeft(actor) <= 0 || medic.In(branch) >= Workmanship.MostPoints) return false;
        (medic.Points ??= new())[branch] = medic.In(branch) + 1;
        if (!actor.Has<MedicComponent>()) AddComponent(actor, medic);
        else
        {
            actor.Set(medic);
            DirtyReliable<MedicComponent>(actor);
        }
        return true;
    }
}
