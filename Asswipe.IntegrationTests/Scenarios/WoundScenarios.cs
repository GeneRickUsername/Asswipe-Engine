using System.Collections;
using System.Numerics;
using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.Body;
using Asswipe.Client.Systems.Combat;
using Asswipe.Client.Systems.UI.Screens;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.AI;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Bones;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Data.Body;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Body;
using Asswipe.Shared.Systems.Body;
using Asswipe.Shared.Components.IK;
using Asswipe.Shared.Components.Physics;
using Asswipe.Systems.Physics;
using Silk.NET.Maths;

namespace Asswipe.IntegrationTests.Scenarios;

/// <summary>
/// Pressing a wound in a fight, in the Arena: a foe with a cut on its right forearm keeps its guard up and throws
/// punches while it presses the cut. The press owns the arms: the left hand stays on the wound and the hurt right arm
/// stays tucked in against the chest, whatever the guard and the punches want. Every check prints a RESULT line (see
/// <see cref="WoundTests"/>).
/// </summary>
[Scenario("wounds")]
public static class WoundScenarios
{
    static T Sys<T>() where T : class => ScenarioApp.Sys<T>();
    static Entity Player => Sys<SinglePlayerSystem>().PlayerEntity;
    static Vector3 Pos(Entity e) => e.Get<TransformComponent>().Position.ToFloat();

    /// <summary>The hand chain's IK target and whether a layer claimed it, as the last pose evaluation left it.</summary>
    static (Vector3 Target, bool Claimed) Chain(Entity e, string hand)
    {
        if (!e.Has<FabrikChainSourceComponent>()) return (Vector3.Zero, false);
        var chains = e.Get<FabrikChainSourceComponent>().Chains;
        if (chains == null) return (Vector3.Zero, false);
        foreach (var c in chains)
            if (c.EndEffectorBone == hand) return (c.TargetPosition.ToFloat(), c.Claimed);
        return (Vector3.Zero, false);
    }

    public static IEnumerator Run()
    {
        for (int i = 0; i < 5; i++) yield return null;
        var sp = Sys<SinglePlayerSystem>();
        bool playing = sp.PlayOnGround("Arena");
        Report.Check("arena", playing, sp.LastError ?? "");
        if (!playing) yield break;
        for (int i = 0; i < 60; i++) yield return null;

        var p = Player;
        Entity foe = Entity.Null;
        ScenarioApp.C.World.Query(new QueryDescription().WithAll<AiComponent, CombatActionComponent, BodyComponent, CirculationComponent, NerveComponent>(), (Entity e) => { if (foe == Entity.Null) foe = e; });
        Report.Check("foe", p != Entity.Null && foe != Entity.Null);
        if (foe == Entity.Null) yield break;
        foe.Remove<AiComponent>(); // the script fights for it
        // The engine holds physics off for its first 10 s: no ragdoll bodies before then.
        for (float w = 0; w < 10.5f; w += ScenarioApp.LastDelta) yield return null;

        var spot = Pos(p) + new Vector3(-1.2f, 0, 0.9f);
        var foeSpot = Pos(p) + new Vector3(2.4f, 0, 0);
        void Hold()
        {
            BalanceScenarios.Place(p, spot, MathF.PI / 2f);
            BalanceScenarios.Place(foe, foeSpot, -MathF.PI / 2f);
        }
        BalanceScenarios.Heal(foe);
        if (foe.Get<RagdollComponent>().Mode != RagdollMode.Animated) Sys<RagdollSystem>().ExitRagdoll(foe, 0.01f);
        for (float t = 0; t < 1f; t += ScenarioApp.LastDelta) { Hold(); foe.Get<CombatActionComponent>().Intent = default; yield return null; }

        var weapons = new WeaponView(foe);
        string held = weapons.Current >= 0 && weapons.Current < weapons.Count ? weapons.IdAt(weapons.Current) ?? "?" : "fists";
        Report.Info($"foe holds {held}");

        // ------------------------------------------------------------------ a cut on the right forearm
        var forearm = BalanceScenarios.Bone(foe, "forearm.R");
        var hand = BalanceScenarios.Bone(foe, "hand.R");
        {
            ref var c = ref foe.Get<CirculationComponent>();
            c.Bleeds ??= new List<Bleed>();
            var bleed = new Bleed
            {
                Id = c.NextBleedId++,
                Kind = WoundKind.Hacking,
                Rate = 0.03f,
                Bone = "forearm.R",
                Point = new Vector3D<double>(0.5 * (forearm.X + hand.X), 0.5 * (forearm.Y + hand.Y), 0.5 * (forearm.Z + hand.Z)),
                Direction = new Vector3(1, 0, 0),
                CutLength = 0.08f,
            };
            c.Bleeds.Add(bleed);
            c.Bleeding += bleed.Rate;
        }

        // ------------------------------------------------------------------ guard and punch while pressing it
        var nerves = Sys<NerveSystem>();
        var care = Sys<WoundCareSystem>();
        int frames = 0, fighting = 0, inCombat = 0, fromPress = 0, tucked = 0, holding = 0, guardClaims = 0;
        float maxWeight = 0f, worstTuck = 0f, worstHold = 0f;
        string tuckHand = "";
        float punchAt = 0.6f;
        for (float t = 0; t < 5f; t += ScenarioApp.LastDelta)
        {
            Hold();
            foe.Get<CombatActionComponent>().Intent.Block = true;
            if (t >= punchAt) { foe.Get<CombatActionComponent>().Intent.Attack = true; punchAt += 1.1f; }
            CirculationSystem.PressWound(foe);
            yield return null;

            if (t < 1.2f) continue; // the hands get there (the press ramps in)
            var n = foe.Get<NerveComponent>();
            var act = foe.Get<CombatActionComponent>();
            frames++;
            if (act.Blocking || act.State is CombatActionState.Windup or CombatActionState.Active or CombatActionState.Recovery) fighting++;
            if (care.InCombat(foe)) inCombat++;
            if (n.ClutchFromPress) fromPress++;
            maxWeight = MathF.Max(maxWeight, n.ClutchWeight);

            // The hurt arm: its hand goes where the tuck sent it (in against the chest), not to the guard or a punch.
            var tuck = nerves.LastTuck;
            tuckHand = tuck.Hand;
            var r = Chain(foe, "hand.R");
            float dTuck = Vector3.Distance(r.Target, tuck.Target.ToFloat());
            if (tuck.Hand == "hand.R" && r.Claimed && dTuck < 0.12f) tucked++;
            worstTuck = MathF.Max(worstTuck, dTuck);

            // The other hand presses the cut.
            var l = Chain(foe, "hand.L");
            float dHold = Vector3.Distance(l.Target, nerves.LastClutch.Wound.ToFloat());
            if ((nerves.LastClutch.Hands & ClutchHands.Left) != 0 && l.Claimed && dHold < 0.15f) holding++;
            worstHold = MathF.Max(worstHold, dHold);
        }
        foe.Get<CombatActionComponent>().Intent = default;

        Report.Info($"press in a fight: {frames} frames, fighting {fighting}, in combat {inCombat}, from press {fromPress}, weight {maxWeight:0.00}; " +
                    $"tucked {tucked} (hand {tuckHand}, worst {worstTuck:0.000} m), holding {holding} (worst {worstHold:0.000} m)");
        Report.Check("press.in-fight", frames > 0 && fighting >= frames * 0.8f && inCombat >= frames * 0.9f, $"fighting {fighting}/{frames}, in combat {inCombat}/{frames}");
        Report.Check("press.owns-arms", fromPress == frames && maxWeight > 0.95f, $"from press {fromPress}/{frames}, clutch weight {maxWeight:0.00}");
        Report.Check("press.holds-wound", holding >= frames * 0.9f, $"{holding}/{frames} frames, worst {worstHold:0.000} m");
        Report.Check("press.tucks-arm", tucked >= frames * 0.9f, $"{tucked}/{frames} frames ({tuckHand}), worst {worstTuck:0.000} m");

        // ------------------------------------------------------------------ let go: the fight gets the arms back
        float weightAfter = 1f;
        for (float t = 0; t < 2f; t += ScenarioApp.LastDelta)
        {
            Hold();
            foe.Get<CombatActionComponent>().Intent.Block = true;
            yield return null;
            weightAfter = foe.Get<NerveComponent>().ClutchWeight;
        }
        var after = foe.Get<NerveComponent>();
        Report.Check("press.lets-go", weightAfter < 0.05f && !after.ClutchFromPress, $"clutch weight {weightAfter:0.00} 2 s after letting go");
        foe.Get<CombatActionComponent>().Intent = default;

        // ------------------------------------------------------------------ wounds stay after the bleeding
        BalanceScenarios.Heal(foe);
        yield return null;
        Sys<ArmorPieceSystem>().StripAll(foe);
        var list = foe.Get<WoundsComponent>().List;
        var damage = Sys<DamageSystem>();
        damage.Strike(foe, "forearm.R", DamageInput.Melee(DamageType.Blade, 1.2f, 12f, 18f, 0.9f) with { IgnoreGuard = true }, -Vector3.UnitX, out var slash);
        damage.Strike(foe, "shin.L", DamageInput.Melee(DamageType.Blunt, 3f, 14f, 60f) with { IgnoreGuard = true }, -Vector3.UnitX, out var smash);
        yield return null;
        string All() => string.Join("; ", list.All.Select(w => $"{WoundWords.Of(w, list.Rules)} {w.Damage:0.0}"));
        var cut = list.All.FirstOrDefault(w => w.Type.ID == "Cut");
        bool sums = Enum.GetValues<Limb>().All(l => MathF.Abs(foe.Get<LimbConditionComponent>().Damage(l) - list.Damage(l)) < 0.01f);
        Report.Check("wounds.of-blows", cut is { State: WoundState.Open } && list.All.Any(w => w.Type.ID == "Broken") && sums && foe.Get<LimbConditionComponent>().ArmR > 5f,
            $"cut {slash.Result.BodyDamage:0.0}, blow {smash.Result.BodyDamage:0.0}: {All()}, sums {sums}");
        if (cut == null) yield break;

        foe.Get<CirculationComponent>().Bleeds!.Clear();
        yield return null;
        yield return null;
        bool clotted = cut.State == WoundState.Clotted && list.All.Contains(cut);
        float before = cut.Damage;
        for (float t = 0; t < 4f; t += ScenarioApp.LastDelta) yield return null;
        Report.Check("wounds.clotted", clotted && cut.Damage < before - 0.05f, $"{before:0.00} -> {cut.Damage:0.00}: {All()}");
        damage.Strike(foe, "forearm.R", DamageInput.Melee(DamageType.Blunt, 2f, 10f, 20f) with { IgnoreGuard = true }, -Vector3.UnitX, out _);
        yield return null;
        Report.Check("wounds.reopen", cut.State == WoundState.Open && foe.Get<CirculationComponent>().Bleeds!.Exists(b => b.Id == cut.BleedId), All());

        // ------------------------------------------------------------------ surgery: every step goes as well as usual
        var surgery = Sys<SurgerySystem>();
        var tools = new Dictionary<string, Entity>();
        var made = new List<string>();
        Entity Tool(string id) => id.Length == 0 ? Entity.Null : tools.TryGetValue(id, out var t) && t.IsAlive() ? t : tools[id] = ScenarioApp.C.PrototypeManager.SpawnFromPrototype(id);
        void Treat(string bone, string tool)
        {
            damage.TryGetColliderPose(foe, bone, out var pose, out _);
            var at = cut.Bone == bone && cut.HasLocal ? cut : null;
            var point = at != null ? Vector3D.Transform(new Vector3D<double>(at.Local.X, at.Local.Y, at.Local.Z), BoneOf(bone).Get<TransformComponent>().WorldMatrix).ToFloat() : pose.Center.ToFloat();
            var held = Tool(tool);
            if (surgery.Find(p, held, foe, bone, point.ToDouble(), Vector3.UnitX) is not { } aim) { made.Add($"nothing with {tool} on {bone}"); return; }
            surgery.Finish(p, held, aim, 0);
            made.Add(aim.Step.ID);
        }
        Entity BoneOf(string bone) => SkeletonHierarchy.BoneMap(foe)[bone];
        cut.Dirt = 0.5f;
        foreach (string tool in new[] { "NeedleAndThread", "SwabPack", "NeedleAndThread" }) Treat("forearm.R", tool);
        foreach (string tool in new[] { "Crowbar", "MetalRod" }) Treat("shin.L", tool);
        yield return null;
        yield return null;
        var broken = list.All.FirstOrDefault(w => w.Type.ID == "Broken");
        Report.Check("surgery.close", cut.Shut && broken is { Shut: true } && !foe.Get<CirculationComponent>().Bleeds!.Exists(b => b.Bone == "forearm.R" && b.Kind != WoundKind.Crushing),
            $"{string.Join(" ", made)}: {All()}");

        made.Clear();
        var liver = Sys<BodySystem>().Organs(foe).First(o => o.Get<OrganComponent>().Kind == OrganKind.Liver);
        liver.Get<OrganComponent>().Health = 20f;
        foreach (string tool in new[] { "Scalpel", "", "BoneSaw", "NeedleAndThread", "", "NeedleAndThread", "SwabPack", "NeedleAndThread" }) Treat(liver.Get<OrganComponent>().Bone, tool);
        Report.Check("surgery.organ", liver.Get<OrganComponent>().Health > 30f && list.All.Where(w => w.Bone == liver.Get<OrganComponent>().Bone && w.Type.Open).All(w => w is { Shut: true, Layer: WoundLayer.None }),
            $"liver {liver.Get<OrganComponent>().Health:0}, {string.Join(" ", made)}: {All()}");

        // ------------------------------------------------------------------ a machine arm and heart
        made.Clear();
        BalanceScenarios.Heal(foe);
        yield return null;
        cut = new Wound(new WoundPrototype(), "", null);
        foreach (string tool in new[] { "ClothPile", "Scalpel", "MetalSaw" }) Treat("upper_arm.L", tool);
        for (int i = 0; i < 3; i++) yield return null;
        float without = foe.Get<LimbConditionComponent>().Function(Limb.ArmL);
        var mesh = foe.Has<SkinnedMeshComponent>() ? foe.Get<SkinnedMeshComponent>().FinalBoneMatrices : null;
        bool hidden = mesh != null && mesh[BoneOf("hand.L").Get<BoneComponent>().BoneIndex].GetDeterminant() < 1e-6f;
        foreach (string tool in new[] { "MachineArm", "Screwdriver" }) Treat("upper_arm.L", tool);
        for (int i = 0; i < 3; i++) yield return null;
        float with = foe.Get<LimbConditionComponent>().Function(Limb.ArmL), bled = foe.Get<CirculationComponent>().Bleeding;
        int woundsBefore = list.All.Count;
        damage.Strike(foe, "forearm.L", DamageInput.Melee(DamageType.Blade, 1.2f, 12f, 18f, 0.9f) with { IgnoreGuard = true }, -Vector3.UnitX, out _);
        yield return null;
        var arm = foe.Get<LimbsComponent>().ArmL;
        bool dry = foe.Get<CirculationComponent>().Bleeding <= bled + 1e-4f && list.All.Count == woundsBefore && arm.Part.Health < arm.Part.MaxHealth;
        arm.Part.Charge = 0.01f;
        for (int i = 0; i < 3; i++) yield return null;
        float flat = foe.Get<LimbConditionComponent>().Function(Limb.ArmL);
        Treat("upper_arm.L", "Battery");
        for (int i = 0; i < 3; i++) yield return null;
        Report.Check("parts.arm", without == 0f && hidden && with > 1f && dry && flat == 0f && foe.Get<LimbConditionComponent>().Function(Limb.ArmL) > 0.5f,
            $"without {without:0.00}, hidden {hidden}, with {with:0.00}, dry {dry}, flat {flat:0.00}, health {arm.Part.Health:0}: {string.Join(" ", made)}: {All()}");

        made.Clear();
        var heart = Sys<BodySystem>().Organs(foe).First(o => o.Get<OrganComponent>().Kind == OrganKind.Heart);
        heart.Get<OrganComponent>().Health = 30f;
        foreach (string tool in new[] { "Scalpel", "", "BoneSaw", "Scalpel" }) Treat("chest", tool);
        var took = Sys<BodySystem>().Organs(foe).First(o => o.Get<OrganComponent>().Out);
        string slot = took.Get<OrganComponent>().Kind.ToString();
        bool stopped = took.Get<OrganComponent>().Function == 0f;
        var loose = Entity.Null;
        ScenarioApp.C.World.Query(new QueryDescription().WithAll<BodyPartComponent>(), (Entity e, ref BodyPartComponent b) => { if (b.Slot.ToString() == slot && !b.Machine) loose = e; });
        float kept = loose == Entity.Null ? -1f : loose.Get<BodyPartComponent>().Health;
        foreach (string tool in new[] { "Machine" + slot, "NeedleAndThread", "", "NeedleAndThread", "NeedleAndThread" }) Treat("chest", tool);
        Report.Check("parts.organ", stopped && kept > 0f && took.Get<OrganComponent>() is { Machine: true, Loose: false, Function: > 0.9f }, $"{slot} kept {kept:0}, {string.Join(" ", made)}: {All()}");
        if (loose != Entity.Null && loose.IsAlive()) Sys<SurgerySystem>().DespawnEntity(loose);
        foreach (var tool in tools.Values) if (tool.IsAlive()) Sys<SurgerySystem>().DespawnEntity(tool);
    }
}
