using System.Collections;
using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Graphics.Passes;
using Asswipe.Client.Managers;
using Asswipe.Client.Systems.Body;
using Asswipe.Client.Systems.Combat;
using Asswipe.Systems.Physics;
using Asswipe.Client.Systems.UI.Screens;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Mesh;
using Asswipe.Shared.Components.Physics;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Combat;
using Silk.NET.Maths;

namespace Asswipe.IntegrationTests.Scenarios;

/// <summary>A creature that is joined from parts, in the Arena: it is shot, bleeds from one part onto the next, and falls. Every check prints a RESULT line.</summary>
[Scenario("creature-body", Small = true)]
public static class CreatureBodyScenarios
{
    private static T Sys<T>() where T : class => ScenarioApp.Sys<T>();

    public static IEnumerator Run()
    {
        for (int i = 0; i < 5; i++) yield return null;
        var sp = Sys<SinglePlayerSystem>();
        bool playing = sp.PlayOnGround("Arena");
        Report.Check("body.arena", playing, sp.LastError ?? "");
        if (!playing) yield break;
        for (int i = 0; i < 10; i++) yield return null;

        var place = sp.PlayerEntity.Get<TransformComponent>().Position + new Vector3D<double>(3, 0, 0);
        var grub = ScenarioApp.C.PrototypeManager.SpawnFromPrototype("ClayGrub");
        grub.Get<TransformComponent>().Position = place;
        if (!grub.Has<TransformDirtyComponent>()) grub.Add(new TransformDirtyComponent());
        for (int i = 0; i < 600 && !(grub.Get<BodyComponent>().Spawned && grub.Has<WoundsComponent>()); i++) yield return null;
        for (int i = 0; i < 3; i++) yield return null;
        var damage = Sys<DamageSystem>();
        var organs = Sys<BodySystem>();
        var profile = damage.ProfileOf(grub);
        Report.Check("body.parts", profile?.Bodies.Count == 11 && organs.Organs(grub).Count == 2 && grub.Get<BodyLayersComponent>().Parts.Count == 8,
            $"{profile?.Bodies.Count} hit shapes, {organs.Organs(grub).Count} organs, {grub.Get<BodyLayersComponent>().Parts.Count} layered");
        if (profile == null) yield break;

        // Blood from the top of the chest runs over the join, onto the arm that is under it.
        var skin = Sys<BodyDamageSystem>();
        int bloody = 0;
        var mesh = Sys<VulkanMeshManager>().GetMesh(grub.Get<RenderMeshComponent>().MeshId)!;
        string PartOf(int triangle)
        {
            uint bone = Asswipe.Client.Graphics.Creatures.BoneShares.Main(mesh.SkinSourceVertices!, mesh.SkinSourceIndices!, triangle * 3);
            return mesh.SkeletonData!.BoneNames[bone].Contains(".L") ? "arm" : "torso";
        }
        bool found = skin.TryFindSkin(grub, place + new Vector3D<double>(0.17, 1.06, 0.03), out var at);
        string from = found ? PartOf((int)at.Triangle) : "";
        // It takes a wound to have a damage map.
        found &= skin.SkinPointToWorld(grub, at, out var spot) && skin.PaintHit(grub, spot, 0.5f, BodyDamageSystem.Stroke.Blood(0.01f, 0.2f));
        for (float t = 0; t < 3f; t += ScenarioApp.LastDelta) { skin.AddBlood(grub, at, 0.004f * ScenarioApp.LastDelta); yield return null; }
        int layer = skin.Textures.IndexOf(grub);
        if (layer > 0)
        {
            var map = skin.Textures.ReadLayer(layer);
            var (vertices, corners) = (mesh.SkinSourceVertices!, mesh.SkinSourceIndices!);
            for (int i = 0; i < corners.Length; i += 3)
            {
                if (PartOf(i / 3) != "arm") continue;
                var uv = (vertices[corners[i]].UV0 + vertices[corners[i + 1]].UV0 + vertices[corners[i + 2]].UV0) / 3f * BodyDamageTextures.Size;
                if (map[((int)uv.Y * BodyDamageTextures.Size + (int)uv.X) * 4 + BodyDamageTextures.ChannelFluid] > 0) bloody++;
            }
        }
        Report.Check("body.blood-crosses", found && from == "torso" && bloody > 0, $"from the {from}, {bloody} bloody triangles on the arm, {skin.ParcelsSent} drops sent, {skin.DrippedOff} dripped");

        // A shot from the front hits what it is aimed at.
        AppliedHit? Shoot(string bone, float up = 0f)
        {
            damage.TryGetColliderPose(grub, bone, out var pose, out _);
            var way = -Vector3.UnitZ;
            var ammo = ScenarioApp.C.PrototypeManager.Index<AmmoPrototype>("Pistol9mm");
            return damage.Raycast(pose.Center + new Vector3D<double>(0, up, 2), way, 5f, out var hit) && hit.Target == grub ? damage.ApplyHit(hit, ammo.ToInput().WithDirection(way)) : null;
        }
        var arm = Shoot("forearm.R");
        Report.Check("body.arm-shot", arm is { Hit.Bone: "forearm.R", Result.Layers: not null }, $"{arm?.Hit.Bone}: {arm?.Result}");
        float Heart() => organs.TryGetOrgan(grub, OrganKind.Heart, out var heart) ? heart.Get<OrganComponent>().Health : -1f;
        float before = Heart();
        var chest = Shoot("chest", 0.06f);
        yield return null;
        Report.Check("body.heart-shot", chest is { Hit.Bone: "chest" } && Heart() < before && grub.Get<WoundsComponent>().List.All.Count() >= 2, $"{chest?.Hit.Bone}: {chest?.Result}, heart {before} to {Heart()}");

        // It falls, and lies still in one piece.
        // The engine holds physics off for its first 10 s.
        for (float t = 0; t < 7f; t += ScenarioApp.LastDelta) yield return null;
        var ragdolls = Sys<RagdollSystem>();
        bool limp = ragdolls.EnterLimp(grub);
        float speed = 0f, stretch = 0f;
        ScenarioApp.Sys<DamageSystem>().TryGetColliderPose(grub, "forearm.L", out var a, out _);
        damage.TryGetColliderPose(grub, "upper_arm.L", out var b, out _);
        double apart = (a.Center - b.Center).Length;
        for (float t = 0; t < 4f; t += ScenarioApp.LastDelta)
        {
            yield return null;
            damage.TryGetColliderPose(grub, "forearm.L", out a, out _);
            damage.TryGetColliderPose(grub, "upper_arm.L", out b, out _);
            stretch = MathF.Max(stretch, (float)((a.Center - b.Center).Length / apart));
            speed = ragdolls.MaxBodySpeed(grub);
        }
        damage.TryGetColliderPose(grub, "head", out var head, out _);
        Report.Check("body.falls", limp && speed < 0.5f && stretch < 1.2f && head.Center.Y < place.Y + 1.0 && head.Center.Y > place.Y - 1.0, $"speed {speed:0.00}, stretched {stretch:0.00}, head {head.Center.Y - place.Y:0.00} m over where it stood");

        if (organs.TryGetOrgan(grub, OrganKind.Brain, out var brain)) brain.Get<OrganComponent>().Health = 0f;
        for (int i = 0; i < 5; i++) yield return null;
        Report.Check("body.dies", grub.Has<DeadComponent>());
    }
}
