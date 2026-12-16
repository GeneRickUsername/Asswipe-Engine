using System.Collections;
using System.Numerics;
using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Client.Graphics.Passes;
using Asswipe.Client.Systems.Body;
using Asswipe.Client.Systems.Combat;
using Asswipe.Client.Systems.Movement;
using Asswipe.Client.Systems.Particles;
using Asswipe.Client.Systems.UI.Screens;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.AI;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Physics;
using Asswipe.Systems.Physics;

namespace Asswipe.IntegrationTests.Scenarios;

/// <summary>
/// Blood in the Arena: blood drops pooling where they land (they go into the puddle and vanish, nothing lingers on the
/// floor), tiny puddles drying up, and fluid on the skin (damage texture B = amount, A = type): it fills each texel only
/// up to full and throws the rest off as drops. Every check prints a RESULT line (see <see cref="FluidTests"/>).
/// </summary>
public static class FluidScenarios
{
    static T Sys<T>() where T : class => ScenarioApp.Sys<T>();
    static Entity Player => Sys<SinglePlayerSystem>().PlayerEntity;
    static Vector3 Pos(Entity e) => e.Get<TransformComponent>().Position.ToFloat();

    public static IEnumerator Run()
    {
        for (int i = 0; i < 5; i++) yield return null;
        var sp = Sys<SinglePlayerSystem>();
        bool playing = sp.Play("Arena");
        Report.Check("arena", playing, sp.LastError ?? "");
        if (!playing) yield break;
        for (int i = 0; i < 60; i++) yield return null;

        var p = Player;
        Entity foe = Entity.Null;
        ScenarioApp.C.World.Query(new QueryDescription().WithAll<AiComponent, CombatActionComponent, BodyComponent, CirculationComponent>(), (Entity e) => { if (foe == Entity.Null) foe = e; });
        Report.Check("foe", p != Entity.Null && foe != Entity.Null);
        if (foe == Entity.Null) yield break;
        foe.Remove<AiComponent>();
        // The engine holds physics off for its first 10 s: no ragdoll bodies before then.
        for (float w = 0; w < 10.5f; w += ScenarioApp.LastDelta) yield return null;

        var spot = Pos(p) + new Vector3(-1.2f, 0, 0.9f);
        Sys<WoundCareSystem>().Enabled = false;
        void HoldPlayer() => BalanceScenarios.Place(p, spot, MathF.PI / 2f);

        // ------------------------------------------------------------------ blood drops pool and vanish on landing
        var particles = Sys<ParticleSystem>();
        var puddles = Sys<PuddleSystem>();
        particles.Clear();
        particles.Pooling = true;
        bool onHit = particles.BloodOnHit;
        particles.BloodOnHit = false;
        int pooled0 = particles.DropsPooled;
        float litres0 = puddles.LitresPooled;
        var from = spot + new Vector3(0.8f, 1.4f, -0.4f);
        particles.EmitBlood(from, new Vector3(0.3f, 0.4f, 0.2f), 12f, 2.5f, 0.06f);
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
        float litres = puddles.LitresPooled - litres0;
        Report.Info($"drops: {emitted} emitted, {pooled} pooled ({litres * 1000f:0} ml) in {landTime:0.00} s, {particles.BloodInFlight} still in flight, at most {maxLanded} left on the floor");
        Report.Check("drops.emitted", emitted > 0, $"{emitted}");
        Report.Check("drops.pool", pooled > 0 && litres > 0.03f, $"{pooled} of {emitted} drops, {litres * 1000f:0} ml");
        Report.Check("drops.vanish", maxLanded == 0 && particles.BloodInFlight == 0, $"{maxLanded} lingering, {particles.BloodInFlight} in flight");
        particles.BloodOnHit = onHit;

        // ------------------------------------------------------------------ tiny puddles dry up, big ones stay
        puddles.Clear();
        float floor = spot.Y; // the player stands on the Arena's floor
        var tiny = puddles.Deposit(spot with { Y = floor } + new Vector3(2.5f, 0f, 0f), ParticleSystem.VenousBlood, puddles.TinyLitres * 0.5f);
        var big = puddles.Deposit(spot with { Y = floor } + new Vector3(-2.5f, 0f, 0f), ParticleSystem.VenousBlood, 0.4f);
        var speck = puddles.Deposit(spot with { Y = floor } + new Vector3(0f, 0f, 2.5f), ParticleSystem.VenousBlood, puddles.MinPuddleLitres * 0.5f);
        int evaporated0 = puddles.Evaporated;
        for (float t = 0; t < puddles.TinyDrySeconds + 1f; t += ScenarioApp.LastDelta) { HoldPlayer(); yield return null; }
        bool tinyGone = !puddles.Puddles.Contains(tiny), bigStays = puddles.Puddles.Contains(big);
        Report.Info($"puddles: tiny {(tinyGone ? "dried up" : "still there")}, big {(bigStays ? "still there" : "gone")}, speck {(speck == Entity.Null ? "soaked in" : "made a puddle")}, {puddles.Evaporated - evaporated0} evaporated, {puddles.Puddles.Count} left");
        Report.Check("puddles.tiny-evaporate", tinyGone && speck == Entity.Null, $"tiny gone {tinyGone}, speck soaked in {speck == Entity.Null}");
        Report.Check("puddles.big-stay", bigStays, $"{puddles.Puddles.Count} left");
        puddles.Clear();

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
    }
}
