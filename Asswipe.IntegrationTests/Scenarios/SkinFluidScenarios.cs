using System.Collections;
using System.Numerics;
using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Client.Graphics.Passes;
using Asswipe.Client.Managers;
using Asswipe.Client.Systems.Body;
using Asswipe.Client.Systems.Combat;
using Asswipe.Client.Systems.Particles;
using Asswipe.Client.Systems.UI.Screens;
using Asswipe.Engine;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Mesh;
using Asswipe.Shared.Engine;
using Silk.NET.Maths;

namespace Asswipe.IntegrationTests.Scenarios;

/// <summary>Fluids between two bodies in the Arena: apart, hand to hand, and falling onto one. Every check prints a RESULT line.</summary>
[Scenario("skin-fluids", Small = true, Renders = true)]
public static class SkinFluidScenarios
{
    private static T Sys<T>() where T : class => ScenarioApp.Sys<T>();

    public static IEnumerator Run()
    {
        for (int i = 0; i < 5; i++) yield return null;
        var sp = Sys<SinglePlayerSystem>();
        bool playing = sp.PlayOnGround("Arena");
        Report.Check("skin.arena", playing, sp.LastError ?? "");
        if (!playing) yield break;
        for (int i = 0; i < 10; i++) yield return null;

        var place = sp.PlayerEntity.Get<TransformComponent>().Position + new Vector3D<double>(0, 0, 6);
        Entity Grub(double x)
        {
            var grub = ScenarioApp.C.PrototypeManager.SpawnFromPrototype("ClayGrub");
            Move(grub, place + new Vector3D<double>(x, 0, 0));
            return grub;
        }
        void Move(Entity e, Vector3D<double> to)
        {
            e.Get<TransformComponent>().Position = to;
            if (!e.Has<TransformDirtyComponent>()) e.Add(new TransformDirtyComponent());
        }
        var (one, two) = (Grub(0), Grub(3));
        for (int i = 0; i < 600 && !(one.Get<BodyComponent>().Spawned && two.Get<BodyComponent>().Spawned && one.Has<WoundsComponent>() && two.Has<WoundsComponent>()); i++) yield return null;
        for (int i = 0; i < 3; i++) yield return null;

        var skin = Sys<BodyDamageSystem>();
        var between = Sys<SkinFluidSystem>();
        var damage = Sys<DamageSystem>();
        var pass = IoCManager.Resolve<BloodFlowPass>();
        // Fluid on a skin (litres), by what it is: what lies there and what still runs.
        float On(Entity e, byte fluid)
        {
            int layer = skin.Textures.IndexOf(e);
            if (layer == 0) return 0f;
            var map = skin.Textures.ReadLayer(layer);
            double units = 0;
            for (int i = 0; i < map.Length; i += 4) if (map[i + BodyDamageTextures.ChannelFluidType] == fluid) units += map[i + BodyDamageTextures.ChannelFluid] / 255.0;
            units += pass.ReadParcels().Where(p => p.Layer == layer && p.Fluid == fluid).Sum(p => p.Volume);
            var mesh = Sys<VulkanMeshManager>().GetMesh(e.Get<RenderMeshComponent>().MeshId)!;
            return (float)(units * skin.FilmLitresPerSquareMetre * pass.MeshFor(mesh, 1f)!.TexelArea);
        }
        Vector3D<double> Hand(Entity e, string bone) { damage.TryGetColliderPose(e, bone, out var pose, out _); return pose.Center; }
        const byte water = BodyDamageTextures.FluidWater, blood = BodyDamageTextures.FluidBlood;

        // Apart: water runs down one, and nothing gets to the other.
        var top = Hand(one, "hand.L") + new Vector3D<double>(-0.08, 0.12, 0);
        bool found = skin.TryFindSkin(one, top, out var at);
        const float poured = 0.012f;
        IEnumerable Pour(string fluid)
        {
            for (float left = poured; left > 0f;)
            {
                float part = MathF.Min(left, poured * ScenarioApp.LastDelta);
                left -= part;
                if (left < 1e-6f) (part, left) = (part + left, 0f);
                found &= skin.AddFluid(one, at, fluid, part);
                yield return null;
            }
            for (float t = 0; t < 0.8f; t += ScenarioApp.LastDelta) yield return null;
        }
        foreach (var step in Pour("Water")) yield return step;
        float wet = On(one, water), dripped = skin.DrippedLitres;
        Report.Check("skin.water-runs", found && wet > 0f && Math.Abs(wet + dripped - poured) < 0.1f * poured, $"{wet * 1000:0.00} ml on it and {dripped * 1000:0.00} ml dripped, of {poured * 1000:0.00} ml");
        Report.Check("skin.apart", between.Touches == 0 && skin.CrossedLitres == 0f && skin.Textures.IndexOf(two) == 0, $"{between.Touches} touches, {skin.CrossedLitres * 1000:0.00} ml crossed");

        // Hand to hand.
        skin.FillFluid(one, BodyDamageTextures.FluidNone, 0f);
        Move(two, two.Get<TransformComponent>().Position + Hand(one, "hand.L") - Hand(two, "hand.R") + new Vector3D<double>(0.05, 0, 0));
        for (int i = 0; i < 5; i++) yield return null;
        dripped = skin.DrippedLitres;
        float landed = between.LitresLanded;
        foreach (var step in Pour(ParticleSystem.VenousBlood)) yield return step;
        float mine = On(one, blood), theirs = On(two, blood), fell = skin.DrippedLitres - dripped - (between.LitresLanded - landed);
        Report.Check("skin.crosses", between.Touches > 0 && skin.CrossedLitres > 0f && theirs > 0f, $"{between.Touches} touches, {skin.CrossedLitres * 1000:0.00} ml crossed, {theirs * 1000:0.00} ml on the other");
        Report.Check("skin.nothing-lost", Math.Abs(mine + theirs + fell - poured) < 0.1f * poured, $"{mine * 1000:0.00} + {theirs * 1000:0.00} ml on them, {fell * 1000:0.00} ml fell, of {poured * 1000:0.00} ml");

        // Water takes the blood along.
        foreach (var step in Pour("Water")) yield return step;
        float after = On(one, blood);
        Report.Check("skin.washes", after < mine * 0.8f, $"blood {mine * 1000:0.00} to {after * 1000:0.00} ml");

        // A drop from above lands on the shoulders, and nothing of it gets to the floor.
        Move(two, place + new Vector3D<double>(3, 0, 0));
        for (int i = 0; i < 5; i++) yield return null;
        var particles = Sys<ParticleSystem>();
        for (float t = 0; t < 1.5f && particles.BloodInFlight > 0; t += ScenarioApp.LastDelta) yield return null;
        landed = between.LitresLanded;
        float had = On(two, water);
        particles.Drip(two.Get<TransformComponent>().Position + new Vector3D<double>(0, 2.2, 0), "Water", 0.004f, Entity.Null);
        for (float t = 0; t < 1f; t += ScenarioApp.LastDelta) yield return null;
        Report.Check("skin.lands", between.LitresLanded - landed > 0.0035f && On(two, water) > had + 0.001f, $"{(between.LitresLanded - landed) * 1000:0.00} of 4 ml landed, water on it {had * 1000:0.00} to {On(two, water) * 1000:0.00} ml");
    }
}
