using System.Collections;
using System.Diagnostics;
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
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Data.Body;
using Asswipe.Shared.Physics;
using Asswipe.Shared.Prototypes.Combat;
using Asswipe.Shared.Systems.Body;

namespace Asswipe.IntegrationTests.Scenarios;

/// <summary>
/// Blows and shots on a real body in the Arena: what the layers take becomes wounds, organs behind them are reached or not,
/// and a broken bone takes the limb. See <see cref="LayerPlayTests"/>. The rules on their own are in <see cref="LayerTests"/>.
/// </summary>
[Scenario("layers", Small = true)]
public static class LayerScenarios
{
    private static T Sys<T>() where T : class => ScenarioApp.Sys<T>();

    private static bool IsBuiltOf(Entity e, string arm) => e.Get<BodyLayersComponent>().Parts.TryGetValue("upper_arm", out var id) && id.Id == arm;

    public static IEnumerator Run()
    {
        for (int i = 0; i < 5; i++) yield return null;
        bool playing = Sys<SinglePlayerSystem>().PlayOnGround("Arena");
        Report.Check("arena", playing, Sys<SinglePlayerSystem>().LastError ?? "");
        if (!playing) yield break;

        // Only until there is a foe with its organs: nothing here needs the physics to be awake.
        Entity foe = Entity.Null;
        for (int i = 0; i < 120 && foe == Entity.Null; i++)
        {
            yield return null;
            ScenarioApp.C.World.Query(new QueryDescription().WithAll<AiComponent, BodyComponent, BodyLayersComponent, LimbConditionComponent, WoundsComponent>(),
                (Entity e, ref BodyComponent body) => { if (foe == Entity.Null && body.Spawned && IsBuiltOf(e, "HumanUpperArm")) foe = e; });
        }
        Report.Check("foe", foe != Entity.Null);
        if (foe == Entity.Null) yield break;
        foe.Remove<AiComponent>();
        Sys<ArmorPieceSystem>().StripAll(foe);
        if (foe.Has<ArmorComponent>()) foe.Remove<ArmorComponent>();

        var damage = Sys<DamageSystem>();
        var organs = Sys<BodySystem>();
        var list = foe.Get<WoundsComponent>().List;
        float Organs() => organs.Organs(foe).Sum(o => o.Get<OrganComponent>().Health);
        float Arm(Limb limb) => foe.Get<LimbConditionComponent>().Function(limb);
        string All() => string.Join("; ", list.All.Select(w => $"{w.Type.ID} on {w.Bone} {w.Damage:0.0}"));
        AppliedHit Strike(string bone, DamageType type, float amount, float sharpness = 0f)
        {
            damage.Strike(foe, bone, DamageInput.Melee(type, 1.5f, 10f, amount, sharpness) with { IgnoreGuard = true }, -Vector3.UnitX, out var hit);
            return hit;
        }

        float before = Organs();
        var punch = Strike("chest", DamageType.Unarmed, 10f).Result;
        Report.Check("punch.stays-outside", punch.Layers != null && punch.BodyDamage > 0f && Organs() == before, punch.ToString());

        var cut = Strike("upper_arm.L", DamageType.Blade, 18f, 0.9f).Result;
        Report.Check("cut.weakens", cut.Wound == WoundKind.Hacking && list.All.Any(w => w.Type.ID == "Cut" && w.Shares != null) && Arm(Limb.ArmL) is > 0.2f and < 0.95f,
            $"arm {Arm(Limb.ArmL):0.00}: {cut}");

        var smash = Strike("forearm.R", DamageType.Blunt, 60f).Result;
        Report.Check("smash.breaks", smash.Layers?.Broke != 0 && list.All.Any(w => w.Type.ID == "Broken") && Arm(Limb.ArmR) <= foe.Get<LimbConditionComponent>().MinFunction + 0.001f,
            $"arm {Arm(Limb.ArmR):0.00}: {smash}; {All()}");

        // Each layer is as worn as the wounds on it say.
        var part = Sys<BodyLayerSystem>().PartOf(foe, "forearm.R")!;
        float worn = BodyLayerSystem.Worn(foe, "forearm.R", part).Sum(), took = smash.Layers!.Harm.Sum();
        Report.Check("wounds.hold-the-harm", MathF.Abs(worn - took) < 0.01f, $"{worn:0.00} of {took:0.00}");

        // Straight at the chest: an arm held up in front would take it instead.
        damage.TryGetColliderPose(foe, "chest", out var chest, out var shape);
        var ammo = ScenarioApp.C.PrototypeManager.Index<AmmoPrototype>("Pistol9mm");
        before = Organs();
        Vector3 way = Vector3.Transform(-Vector3.UnitZ, foe.Get<TransformComponent>().Rotation);
        BoneColliderMath.Raycast(shape!, chest, chest.Center - way.ToDouble(), way, 2f, out var at);
        var shot = damage.ApplyHit(new CharacterRayHit(foe, "chest", shape!, at.Point, at.Normal, at.Distance), ammo.ToInput().WithDirection(way));
        Report.Check("shot.goes-through", shot.Result.Layers is { Inside: > 0f } && shot.Result.ResidualVelocityMps < 360f && Organs() < before,
            $"{shot.Hit.Bone}: {shot.Result}, organs {before:0.0} to {Organs():0.0}");
        yield return null;

        // What a hit costs, with everything that listens to it.
        const int Hits = 100;
        BalanceScenarios.Heal(foe);
        yield return null;
        var clock = Stopwatch.StartNew();
        var layers = Sys<BodyLayerSystem>();
        var kind = ScenarioApp.C.PrototypeManager.Index<DamagePrototype>("Hacking");
        for (int i = 0; i < Hits; i++) layers.Blow(foe, "forearm.L", layers.PartOf(foe, "forearm.L")!, kind, 18f);
        double inLayers = clock.Elapsed.TotalMilliseconds / Hits;
        clock.Restart();
        for (int i = 0; i < Hits; i++) Strike("forearm.L", DamageType.Blunt, 5f);
        double whole = clock.Elapsed.TotalMilliseconds / Hits;
        Report.Check("hit.cheap", inLayers < 0.1, $"{inLayers * 1000:0.0} us in the layers, {whole:0.00} ms for the whole hit");

        // An axe at the shoulder, until the arm is off. It lies there, and what is left bleeds.
        BalanceScenarios.Heal(foe);
        yield return null;
        int blows = 0;
        while (blows < 12 && LimbSystem.StateOf(foe, Limb.ArmL) == LimbState.On)
        {
            Strike("upper_arm.L", DamageType.Blade, 55f, 0.7f);
            blows++;
        }
        yield return null;
        int arms = 0;
        ScenarioApp.C.World.Query(new QueryDescription().WithAll<BodyPartComponent>(), (ref BodyPartComponent p) => { if (p.Slot == PartSlot.Arm) arms++; });
        Report.Check("axe.takes-the-arm", blows > 1 && LimbSystem.StateOf(foe, Limb.ArmL) == LimbState.Gone && arms == 1 && list.All.Any(w => w.Type.ID == "Stump") && Arm(Limb.ArmL) < 0.1f,
            $"{blows} blows, {arms} arms, function {Arm(Limb.ArmL):0.00}: {All()}");

        // A bug has its shell on, and nothing breaks.
        Entity bug = Entity.Null;
        ScenarioApp.C.World.Query(new QueryDescription().WithAll<BodyLayersComponent, WoundsComponent>(), (Entity e) => { if (bug == Entity.Null && IsBuiltOf(e, "BugUpperArm")) bug = e; });
        AppliedHit shell = default;
        if (bug != Entity.Null) damage.Strike(bug, "shin.L", DamageInput.Melee(DamageType.Blade, 1.5f, 10f, 30f, 0.9f) with { IgnoreGuard = true }, -Vector3.UnitX, out shell);
        Report.Check("bug.shell", shell.Result.Layers is { Numb: > 0f } && !bug.Has<ArmorComponent>(), $"{shell.Result}");
    }
}
