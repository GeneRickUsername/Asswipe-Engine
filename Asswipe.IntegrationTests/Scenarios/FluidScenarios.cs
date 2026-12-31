using Silk.NET.Maths;
using Asswipe.Client.Systems.Combat;
using Asswipe.Shared.Machines;
using Asswipe.Shared.Components.Machines;
using Asswipe.Client.Systems.Machines;
using System.Collections;
using System.Numerics;
using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Client.Graphics.Passes;
using Asswipe.Client.Systems.Body;
using Asswipe.Client.Systems.Hands;
using Asswipe.Client.Systems.Particles;
using Asswipe.Client.Systems.Spills;
using Asswipe.Engine;
using Asswipe.Shared.Systems.EntityEffects;
using Asswipe.Shared.Systems.Spills;
using Asswipe.Client.Systems.UI.Screens;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.AI;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Spills;
using Asswipe.Shared.EntityEffects;
using Asswipe.Shared.EntityEffects.Effects;
using Asswipe.Shared.Prototypes.Body;
using Asswipe.Shared.Systems.Body;
using Asswipe.Shared.EntityEffects.Conditions;

namespace Asswipe.IntegrationTests.Scenarios;

/// <summary>
/// Blood in the Arena: blood drops pooling where they land (they go into the puddle and vanish, nothing lingers on the
/// floor), tiny puddles drying up, and fluid on the skin (damage texture B = amount, A = type): it fills each texel only
/// up to full and throws the rest off as drops. Every check prints a RESULT line (see <see cref="FluidTests"/>).
/// </summary>
[Scenario("fluids")]
public static class FluidScenarios
{
    static T Sys<T>() where T : class => ScenarioApp.Sys<T>();
    static Entity Player => Sys<SinglePlayerSystem>().PlayerEntity;
    static Vector3 Pos(Entity e) => e.Get<TransformComponent>().Position.ToFloat();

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
        ScenarioApp.C.World.Query(new QueryDescription().WithAll<AiComponent, CombatActionComponent, BodyComponent, CirculationComponent>(), (Entity e) => { if (foe == Entity.Null) foe = e; });
        Report.Check("foe", p != Entity.Null && foe != Entity.Null);
        if (foe == Entity.Null) yield break;
        foe.Remove<AiComponent>();

        GlobChecks.Run();

        // ------------------------------------------------------------------ fluid entity effects (nutrients in the blood)
        foreach (var step in FluidEffects(foe)) yield return step;
        // The engine holds physics off for its first 10 s: no ragdoll bodies before then.
        for (float w = 0; w < 10.5f; w += ScenarioApp.LastDelta) yield return null;

        var spot = Pos(p) + new Vector3(-1.2f, 0, 0.9f);
        Sys<WoundCareSystem>().Enabled = false;
        void HoldPlayer() => BalanceScenarios.Place(p, spot, MathF.PI / 2f);

        // ------------------------------------------------------------------ blood drops pool and vanish on landing
        var particles = Sys<ParticleSystem>();
        var spills = Sys<SpillSystem>();
        var landed = Sys<SpillSyncSystem>();
        particles.Clear();
        particles.Pooling = true;
        bool onHit = particles.BloodOnHit;
        particles.BloodOnHit = false;
        int pooled0 = particles.DropsPooled;
        float litres0 = landed.LitresLanded;
        var from = spot + new Vector3(0.8f, 1.4f, -0.4f);
        particles.EmitBlood(from.ToDouble(), new Vector3(0.3f, 0.4f, 0.2f), 12f, 2.5f, 0.06f);
        yield return null;
        int emitted = particles.BloodInFlight;
        int maxLanded = 0;
        float landTime = 0f;
        for (; landTime < 5f; landTime += ScenarioApp.LastDelta)
        {
            HoldPlayer();
            yield return null;
            maxLanded = Math.Max(maxLanded, particles.Landed);
            if (particles.BloodInFlight == 0) break;
        }
        // A little longer: anything that settled would still be showing.
        for (float t = 0; t < 1f; t += ScenarioApp.LastDelta) { HoldPlayer(); yield return null; maxLanded = Math.Max(maxLanded, particles.Landed); }
        int pooled = particles.DropsPooled - pooled0;
        float litres = landed.LitresLanded - litres0;
        Report.Info($"drops: {emitted} emitted, {pooled} pooled ({litres * 1000f:0} ml) in {landTime:0.00} s, {particles.BloodInFlight} still in flight, at most {maxLanded} left on the floor");
        Report.Check("drops.emitted", emitted > 0, $"{emitted}");
        Report.Check("drops.pool", pooled > 0 && litres > 0.03f, $"{pooled} of {emitted} drops, {litres * 1000f:0} ml");
        Report.Check("drops.vanish", maxLanded == 0 && particles.BloodInFlight == 0, $"{maxLanded} lingering, {particles.BloodInFlight} in flight");
        particles.BloodOnHit = onHit;

        // ------------------------------------------------------------------ what lands is in the world's cells, and stays there
        double pool = spills.All().Sum(m => m.Map.Total);
        Report.Check("spill.kept", Math.Abs(pool - litres) < 0.1 * litres, $"{litres * 1000f:0} ml landed, {pool * 1000:0} ml on the floor");
        spills.Clear();
        spills.Pour((spot + new Vector3(2.5f, 0f, 0f)).ToDouble(), Vector3.UnitY, ParticleSystem.VenousBlood, 5.0);
        for (float t = 0; t < 5f; t += ScenarioApp.LastDelta) { HoldPlayer(); yield return null; }
        var map = spills.Open;
        Report.Check("spill.spreads", map != null && Math.Abs(map.Total - 5.0) < 0.2 && map.Patches.Count is >= 4 and <= 9, $"{map?.Total:0.00} L in {map?.Patches.Count} patches");
        var pass = IoCManager.Resolve<PuddleRenderPass>();
        Report.Check("glob.drawn", pass.PuddleCount == map?.Patches.Count && pass.PoolCount == 0, $"{pass.PuddleCount} drawn, {pass.PoolCount} as pools");
        // A tank's worth in one place stands deep enough to be a pool until it has run out over the floor, however few frames a second there are.
        spills.Pour((spot + new Vector3(2.5f, 0f, 0f)).ToDouble(), Vector3.UnitY, "Water", 4000.0);
        int pools = 0;
        for (int i = 0; i < 20; i++) { HoldPlayer(); yield return null; pools = Math.Max(pools, pass.PoolCount); }
        Report.Check("glob.pools", pools > 0, $"{pass.PuddleCount} drawn, at most {pools} as pools");
        spills.Clear();

        // ------------------------------------------------------------------ a mop in the player's hand
        foreach (var step in Mopping(p, spot, HoldPlayer)) yield return step;
        foreach (var step in Heap(p, spot)) yield return step;
        for (int i = 0; i < 10; i++) { HoldPlayer(); yield return null; }

        // ------------------------------------------------------------------ fluid on the skin: B amount, A type, capped
        var damage = Sys<BodyDamageSystem>();
        var textures = damage.Textures;
        damage.BloodFlow = false; // only what is painted here
        var chest = foe.Get<TransformComponent>().Position + new Silk.NET.Maths.Vector3D<double>(0, 1.3, 0);
        bool painted = damage.PaintHit(foe, chest, 0.5f, new BodyDamageSystem.Stroke(BodyDamageTextures.ChannelDirt, 0.08f, 0.6f), BodyDamageSystem.Stroke.Blood(0.06f, 0.9f));
        for (int i = 0; i < 4; i++) { HoldPlayer(); yield return null; }
        int layer = textures.IndexOf(foe);
        Report.Check("skin.painted", painted && layer > 0, $"painted {painted}, layer {layer}");
        if (layer == 0) yield break;
        var first = textures.ReadLayer(layer);
        int bloodTexels = 0, dirtTexels = 0, maxBlood = 0, wrongType = 0;
        for (int i = 0; i < first.Length; i += 4)
        {
            if (first[i + BodyDamageTextures.ChannelDirt] > 0) dirtTexels++;
            int amount = first[i + BodyDamageTextures.ChannelFluid];
            if (amount == 0) continue;
            bloodTexels++;
            maxBlood = Math.Max(maxBlood, amount);
            if (first[i + BodyDamageTextures.ChannelFluidType] != BodyDamageTextures.FluidBlood) wrongType++;
        }
        Report.Info($"skin: {bloodTexels} bloody texels (most {maxBlood}/255), {dirtTexels} dirty texels, {wrongType} bloody texels not typed blood");
        Report.Check("skin.channels", bloodTexels > 0 && dirtTexels > 0 && wrongType == 0, $"blood {bloodTexels}, dirt {dirtTexels}, wrong type {wrongType}");

        // The same blood again on the same spot: the texels that are nearly full take what they can, the rest runs off.
        long overflow0 = textures.OverflowUnits;
        int spills0 = damage.Spills;
        int inFlight0 = particles.BloodInFlight;
        damage.PaintHit(foe, chest, 0.5f, BodyDamageSystem.Stroke.Blood(0.06f, 0.9f));
        int maxInFlight = inFlight0;
        for (int i = 0; i < 8; i++) { HoldPlayer(); yield return null; maxInFlight = Math.Max(maxInFlight, particles.BloodInFlight); }
        var second = textures.ReadLayer(layer);
        int over = 0, fuller = 0;
        for (int i = BodyDamageTextures.ChannelFluid; i < second.Length; i += 4)
        {
            if (second[i] > first[i]) fuller++;
            if (second[i] == 255 && first[i] > 0 && second[i + 1] != BodyDamageTextures.FluidBlood) over++;
        }
        long spilledUnits = textures.OverflowUnits - overflow0;
        Report.Info($"skin again: {fuller} texels took more, {spilledUnits} units did not fit ({damage.SpilledLitres * 1000f:0.0} ml thrown off in {damage.Spills - spills0} spills), up to {maxInFlight} drops in flight");
        Report.Check("skin.fills-to-capacity", fuller > 0 && over == 0, $"{fuller} took more, {over} bad");
        Report.Check("skin.overflow-drops", spilledUnits > 0 && damage.Spills > spills0 && maxInFlight > inFlight0, $"{spilledUnits} units, {damage.Spills - spills0} spills, {maxInFlight - inFlight0} drops");
        damage.BloodFlow = true;

        foreach (var step in BoardWork(p)) yield return step;
    }

    /// <summary>Any tool that is good enough does the work on a machine's board.</summary>
    static IEnumerable BoardWork(Entity p)
    {
        var tools = Sys<BoardToolSystem>();
        var hands = Sys<HandsSystem>();
        var proto = ScenarioApp.C.PrototypeManager;
        var machine = proto.SpawnFromPrototype("VendingMachine");
        var stand = p.Get<TransformComponent>().Position;
        machine.Get<TransformComponent>().Position = stand + new Silk.NET.Maths.Vector3D<double>(20, 0, 0);
        for (int i = 0; i < 3; i++) yield return null;
        BoardFrame Bay() => BoardBays.FrameOf(in machine.Get<TransformComponent>(), in machine.Get<BoardBayComponent>());
        void Stand()
        {
            var at = Bay().Center + (Bay().Normal * 0.55f).ToDouble();
            BalanceScenarios.Place(p, new Vector3((float)at.X, (float)stand.Y, (float)at.Z), MathF.Atan2(-Bay().Normal.X, -Bay().Normal.Z));
        }
        bool Use(Vector2 at, bool click, out string message) =>
            tools.Use(p, Bay().World(at) + Bay().Normal.ToDouble(), -Bay().Normal, click, out message);
        Entity Take(string id)
        {
            if (HandsSystem.Held(HandsSystem.Active(p)) is var had && had != Entity.Null) hands.LetGo(p, had);
            var item = proto.SpawnFromPrototype(id);
            item.Get<TransformComponent>().Position = p.Get<TransformComponent>().Position + new Silk.NET.Maths.Vector3D<double>(0, 1, 0);
            Sys<HandReachSystem>().Grab(p, item);
            return item;
        }

        string said = "";
        int Out() => BitOperations.PopCount((uint)machine.Get<BoardBayComponent>().ScrewsOut);
        foreach (string id in new[] { "KnifeItem", "Screwdriver" })
        {
            Stand();
            Take(id);
            for (int i = 0; i < 240 && HandReachSystem.Busy(p); i++) { Stand(); yield return null; }
            foreach (var screw in BoardBays.Screws) { Stand(); Use(screw, true, out said); yield return null; }
            if (id == "KnifeItem") Report.Check("tool.wrong", Out() == 0, $"{Out()} screws out with a knife: {said}");
        }
        Report.Check("tool.screws", machine.Get<BoardBayComponent>().CoverOff, $"{Out()} screws out: {said}");
        if (!machine.Get<BoardBayComponent>().CoverOff) yield break;

        Stand();
        Take("KnifeItem");
        for (int i = 0; i < 240 && HandReachSystem.Busy(p); i++) { Stand(); yield return null; }
        var plain = Sys<CombatActionSystem>().ModifiersOf(p);
        HandsSystem.Held(HandsSystem.Active(p)).Add(new Asswipe.Shared.Components.Items.ItemQualityComponent { Quality = 2 });
        var fine = Sys<CombatActionSystem>().ModifiersOf(p);
        Report.Check("quality.counts", (fine.AttackRoll - plain.AttackRoll, fine.DefenseRoll - plain.DefenseRoll, fine.Speed - plain.Speed, fine.Damage - plain.Damage) == (2, 2, 2, 2),
            $"attack {plain.AttackRoll} to {fine.AttackRoll}, defense {plain.DefenseRoll} to {fine.DefenseRoll}, speed {plain.Speed} to {fine.Speed}, damage {plain.Damage} to {fine.Damage}");
        // The first click makes the board keep its wires as a list, so what is cut shows from the second on.
        int before = -1, after = -1;
        for (float y = -0.23f; y < 0.23f && (before < 0 || after >= before); y += 0.01f)
        for (float x = -0.39f; x < 0.39f && (before < 0 || after >= before); x += 0.01f)
        {
            if (!Use(new Vector2(x, y), false, out said) || said != "wire") continue;
            before = after < 0 ? int.MaxValue : after;
            Stand();
            Use(new Vector2(x, y), true, out said);
            after = machine.Get<BoardComponent>().Wires?.Count ?? -1;
            if (before == int.MaxValue) before = -1;
        }
        Report.Check("tool.knife-cuts-wires", before > 0 && after == before - 1, $"{before} wires, then {after}: {said}");
    }

    /// <summary>The player draws a mop over blood on the floor and wrings it into a bucket. Nothing gets lost on the way.</summary>
    static IEnumerable Heap(Entity p, Vector3 spot)
    {
        var spills = Sys<SpillSystem>();
        double Feet() => p.Get<TransformComponent>().Position.Y;
        double before = Feet();
        spills.Pour(spot.ToDouble(), Vector3.UnitY, "Sand", 3000);
        double most = 0.0, fastest = 0.0, last = before;
        for (float t = 0f; t < 2f; t += ScenarioApp.LastDelta)
        {
            yield return null;
            fastest = Math.Max(fastest, Feet() - last);
            last = Feet();
            most = Math.Max(most, last - before);
        }
        int boxes = Sys<PileColliderSystem>().Count;
        double all = spills.All().Sum(m => m.Map.Total);
        spills.Clear();
        for (float t = 0f; t < 1.5f; t += ScenarioApp.LastDelta) yield return null;
        double after = Feet() - before;
        Report.Check("pile.lifts", most is > 0.7 and < 1.4 && fastest < 0.35 && Math.Abs(all - 3000) < 0.01 && boxes >= 5 && Math.Abs(after) < 0.1 && Sys<PileColliderSystem>().Count == 0,
            $"lifted {most:0.00} m, at most {fastest:0.00} m in a frame, {boxes} boxes, {all:0.0} L, {after:0.00} m after it was gone");
    }

    static IEnumerable Mopping(Entity p, Vector3 spot, Action hold)
    {
        var spills = Sys<SpillSystem>();
        var input = Sys<CleaningInputSystem>();
        var hands = Sys<HandsSystem>();
        var proto = ScenarioApp.C.PrototypeManager;
        var mop = proto.SpawnFromPrototype("Mop");
        var bucket = proto.SpawnFromPrototype("Bucket");
        bool made = mop.Has<FluidVesselComponent>() && bucket.Has<FluidVesselComponent>() && proto.TryGetEntityPrototype("Broom") != null && proto.TryGetEntityPrototype("Shovel") != null;
        var hand = HandsSystem.Active(p);
        if (HandsSystem.Held(hand) is var had && had != Entity.Null) hands.LetGo(p, had);
        mop.Get<TransformComponent>().Position = (spot + new Vector3(0.4f, 0.1f, 0.2f)).ToDouble();
        bool held = made && Sys<HandReachSystem>().Grab(p, mop);
        for (int i = 0; i < 240 && HandReachSystem.Busy(p); i++) { hold(); yield return null; }
        held &= HandsSystem.Held(HandsSystem.Active(p)) == mop;
        Report.Check("clean.held", held, $"made {made}, held {held}");
        if (!held) yield break;

        Vector3 at = spot + new Vector3(0.8f, 0f, 0.3f);
        spills.Pour(at.ToDouble(), Vector3.UnitY, ParticleSystem.VenousBlood, 1.0);
        for (int i = 0; i < 10; i++) { hold(); yield return null; }
        bool worked = false;
        for (float t = 0f; t < 4f; t += ScenarioApp.LastDelta)
        {
            hold();
            var eye = at + new Vector3(0.3f * MathF.Sin(t * 5f), 3f, 0.3f * MathF.Cos(t * 3f));
            worked |= input.Draw(p, eye.ToDouble(), -Vector3.UnitY, ScenarioApp.LastDelta);
            yield return null;
        }
        double inMop = mop.Get<FluidVesselComponent>().Total, left = spills.All().Sum(m => m.Map.Total);
        Report.Check("clean.mop", worked && inMop > 0.5 && inMop + left is > 0.95 and <= 1.0001, $"drew {worked}, {inMop:0.000} L in the mop, {left:0.000} L on the floor");

        bucket.Get<TransformComponent>().Position = (spot + new Vector3(0.5f, 0.15f, 0.2f)).ToDouble();
        bool reached = Sys<HandReachSystem>().Interact(p, bucket);
        for (int i = 0; i < 240 && HandReachSystem.Busy(p); i++) { hold(); yield return null; }
        double inBucket = bucket.Get<FluidVesselComponent>().Total;
        Report.Check("clean.wring", reached && mop.Get<FluidVesselComponent>().Total < 1e-6 && Math.Abs(inBucket - inMop) < 1e-6, $"reached {reached}, {inBucket:0.000} L in the bucket");
        hands.LetGo(p, mop);
        ScenarioApp.C.World.Destroy(mop);
        ScenarioApp.C.World.Destroy(bucket);
        spills.Clear();
    }

    /// <summary>
    /// The nutrients' entity effects (Fluids.yml): they load from YAML by their <c>type</c>, make blood from water while the
    /// body is short (on its fluid containers) and heal hurt limbs (on its body), and a directed handler skips an entity
    /// without its component.
    /// </summary>
    static IEnumerable FluidEffects(Entity foe)
    {
        var fluids = Sys<FluidSystem>();
        var proto = ScenarioApp.C.PrototypeManager.TryIndex<FluidPrototype>(FluidContainersComponent.Nutrients);
        var kinds = proto?.Effects.Select(fx => fx.GetType().Name).ToList() ?? new List<string>();
        bool conditioned = proto != null && proto.Effects.All(fx => fx.Conditions.Count > 0 && fx.Conditions[0] is InContainer);
        Report.Check("effects.loaded", kinds.Contains(nameof(RegenerateBlood)) && kinds.Contains(nameof(HealBody)) && conditioned,
            $"Nutrients effects: [{string.Join(", ", kinds)}], InContainer conditions {conditioned}");

        for (int i = 0; i < 30 && !foe.Get<CirculationComponent>().Initialized; i++) yield return null;
        var stream = fluids.Container(foe, FluidContainersComponent.Bloodstream);
        if (stream == null || !foe.Get<CirculationComponent>().Initialized) { Report.Check("effects.regen", false, "no bloodstream or circulation"); yield break; }

        // Short of a litre of blood: the nutrients and water make it back faster than the reserves alone. The stomach is
        // emptied meanwhile so it doesn't top the bloodstream's water back up.
        var stomach = fluids.Container(foe, FluidContainersComponent.Stomach);
        var stomachHeld = stomach?.Contents.ToList();
        stomach?.Contents.Clear();
        ref var circ = ref foe.Get<CirculationComponent>();
        circ.Blood = circ.MaxBlood - 1f;
        fluids.Tick(foe, 1f); // the bloodstream drops to match
        float reserve = foe.Get<BloodstreamComponent>().ReserveBloodRegen;
        float food0 = stream.Get(FluidContainersComponent.Nutrients), water0 = stream.Get(FluidContainersComponent.Water);
        float blood0 = foe.Get<CirculationComponent>().Blood;
        fluids.Tick(foe, 1f);
        var bs = foe.Get<BloodstreamComponent>();
        float made = foe.Get<CirculationComponent>().Blood - blood0;
        float food1 = stream.Get(FluidContainersComponent.Nutrients), water1 = stream.Get(FluidContainersComponent.Water);
        Report.Info($"regen: {made * 1000f:0.00} ml blood in 1 s (reserves {reserve * 1000f:0.00} ml), nutrients {food0 * 1000f:0.000} -> {food1 * 1000f:0.000} ml, water {water0 * 1000f:0.00} -> {water1 * 1000f:0.00} ml");
        Report.Check("effects.regen", made > reserve * 1.5f && food1 < food0 && water1 < water0 && MathF.Abs(bs.LastRegen - made) < 1e-5f,
            $"{made * 1000f:0.00} ml made, reserves {reserve * 1000f:0.00} ml, nutrients used {(food0 - food1) * 1000f:0.000} ml, water used {(water0 - water1) * 1000f:0.00} ml");
        circ = ref foe.Get<CirculationComponent>();
        circ.Blood = circ.MaxBlood;
        if (stomach != null) foreach (var (id, litres) in stomachHeld) stomach.Contents[id] = litres;

        // A hurt arm: the nutrients heal it through the body.
        bool hadLimbs = foe.Has<LimbConditionComponent>();
        if (!hadLimbs) foe.Add(new LimbConditionComponent());
        WoundWork.Hurt(foe, "Bruise", Limb.ArmL, 10f);
        food0 = stream.Get(FluidContainersComponent.Nutrients);
        fluids.Tick(foe, 1f);
        float arm = foe.Get<LimbConditionComponent>().ArmL;
        float healed = foe.Get<MetabolizerComponent>().LastHealed;
        food1 = stream.Get(FluidContainersComponent.Nutrients);
        Report.Info($"heal: arm 10 -> {arm:0.000}, {healed:0.000} points healed, nutrients {food0 * 1000f:0.000} -> {food1 * 1000f:0.000} ml");
        Report.Check("effects.heal", arm < 10f && healed > 0f && food1 < food0, $"arm {arm:0.000}, healed {healed:0.000}");
        WoundWork.Clear(foe);

        // Directed: HealBody is handled for Entity<BodyComponent>, so a bare entity with a hurt arm is left alone.
        var bare = ScenarioApp.C.World.Create(new LimbConditionComponent { ArmL = 5f });
        bool applied = Sys<EntityEffectSystem>().TryApply(new HealBody { Rate = 10f, PerPoint = 0f }, new EntityEffectArgs(bare, 1f, Quantity: 1f));
        float bareArm = bare.Get<LimbConditionComponent>().ArmL;
        // ...and the same effect on the foe goes through.
        WoundWork.Hurt(foe, "Bruise", Limb.ArmL, 5f);
        Sys<EntityEffectSystem>().TryApply(new HealBody { Rate = 10f, PerPoint = 0f, NeedsOxygen = false }, new EntityEffectArgs(foe, 1f, Quantity: 1f));
        float foeArm = foe.Get<LimbConditionComponent>().ArmL;
        WoundWork.Clear(foe);
        if (!hadLimbs) foe.Remove<LimbConditionComponent>();
        ScenarioApp.C.World.Destroy(bare);
        Report.Check("effects.directed", applied && bareArm == 5f && foeArm < 5f, $"bare entity arm {bareArm}, foe arm {foeArm}");

        // A plain fluid container (no Bloodstream, no Metabolizer) only holds: its nutrients do nothing to it.
        var jug = new FluidContainersComponent();
        jug.Containers.Add(new FluidContainerDefinition
        {
            Id = FluidContainersComponent.Bloodstream,
            Capacity = 2f,
            Contents = new() { [FluidContainersComponent.Nutrients] = 0.1f, [FluidContainersComponent.Water] = 0.5f }
        });
        var plain = ScenarioApp.C.World.Create(jug, new LimbConditionComponent { ArmL = 5f });
        fluids.Tick(plain, 1f);
        float plainFood = fluids.Container(plain, FluidContainersComponent.Bloodstream)?.Get(FluidContainersComponent.Nutrients) ?? -1f;
        float plainArm = plain.Get<LimbConditionComponent>().ArmL;
        ScenarioApp.C.World.Destroy(plain);
        Report.Check("effects.containers-only", MathF.Abs(plainFood - 0.1f) < 1e-6f && plainArm == 5f, $"nutrients {plainFood * 1000f:0.000} ml, arm {plainArm}");

        // A torn stomach: the container is attached to the stomach organ, so it leaks into the bloodstream as the organ
        // is hurt, and the acid there hurts and eats at the other organs.
        var stomachBox = fluids.Container(foe, FluidContainersComponent.Stomach);
        Entity stomachOrgan = Entity.Null;
        foreach (var o in foe.Get<BodyComponent>().OrganEntities ?? new List<Entity>())
            if (o.Has<OrganComponent>() && o.Get<OrganComponent>().Kind == OrganKind.Stomach) stomachOrgan = o;
        Report.Check("leak.attached", stomachBox != null && stomachOrgan != Entity.Null && stomachBox.Attached == stomachOrgan,
            $"stomach container attached to {(stomachBox?.Attached ?? Entity.Null).Id}, stomach organ {stomachOrgan.Id}");
        if (stomachBox == null || stomachOrgan == Entity.Null) yield break;
        ref var so = ref stomachOrgan.Get<OrganComponent>();
        float soHealth = so.Health;
        so.Health = so.MaxHealth * 0.3f;
        Entity other = Entity.Null;
        foreach (var o in foe.Get<BodyComponent>().OrganEntities)
            if (o != stomachOrgan && o.Has<OrganComponent>() && o.Get<OrganComponent>().Kind != OrganKind.Brain) { other = o; break; }
        float otherHealth = other != Entity.Null ? other.Get<OrganComponent>().Health : 0f;
        string Acids(FluidContainer c) => $"{(c.Get("HydrochloricAcid") + c.Get("GastricAcid")) * 1000f:0.00} ml acid";
        float stomachVol0 = stomachBox.Volume, acid0 = stream.Get("HydrochloricAcid") + stream.Get("GastricAcid");
        float pain0 = foe.Get<NerveComponent>().PendingPain;
        string before = $"stomach {stomachVol0 * 1000f:0} ml, blood {Acids(stream)}";
        fluids.Tick(foe, 1f);
        fluids.Tick(foe, 1f);
        float stomachVol1 = stomachBox.Volume, acid1 = stream.Get("HydrochloricAcid") + stream.Get("GastricAcid");
        float pain1 = foe.Get<NerveComponent>().PendingPain;
        float otherAfter = other != Entity.Null ? other.Get<OrganComponent>().Health : 0f;
        Report.Info($"leak: {before} -> stomach {stomachVol1 * 1000f:0} ml, blood {Acids(stream)}, integrity {stomachBox.Integrity:0.00}, pain {pain0:0.0} -> {pain1:0.0}, organ {otherHealth:0.000} -> {otherAfter:0.000}");
        Report.Check("leak.into-blood", stomachVol1 < stomachVol0 && acid1 > acid0 && stomachBox.Integrity < 0.5f,
            $"integrity {stomachBox.Integrity:0.00}, stomach {stomachVol0 * 1000f:0} -> {stomachVol1 * 1000f:0} ml, blood acid {acid0 * 1000f:0.00} -> {acid1 * 1000f:0.00} ml");
        Report.Check("leak.acid-hurts", pain1 > pain0 && otherAfter < otherHealth, $"pain {pain0:0.00} -> {pain1:0.00}, organ {otherHealth:0.000} -> {otherAfter:0.000}");
        stomachOrgan.Get<OrganComponent>().Health = soHealth;
        if (other != Entity.Null) other.Get<OrganComponent>().Health = otherHealth;
        foe.Get<NerveComponent>().PendingPain = pain0;
        circ = ref foe.Get<CirculationComponent>();
        circ.Blood = circ.MaxBlood;
        fluids.Restore(foe);
    }
}
