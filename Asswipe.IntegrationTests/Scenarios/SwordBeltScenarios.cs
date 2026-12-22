using System.Collections;
using System.Globalization;
using System.Numerics;
using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Client.Managers;
using Asswipe.Client.Systems.Combat;
using Asswipe.Client.Systems.Inventory;
using Asswipe.Client.Systems.UI.Screens;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Animation;
using Asswipe.Shared.Components.AI;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Mesh;
using Asswipe.Shared.Engine;

namespace Asswipe.IntegrationTests.Scenarios;

/// <summary>
/// Sword belts in the Arena: the player and the armored foe (every human body) spawn wearing a sword belt with the sword
/// sheathed on the right hip, drawn from sword.obj (its three objects loaded as one mesh), while they still fight with
/// their fists; the bug wears none. Every check prints a RESULT line (see <see cref="SwordBeltTests"/>).
/// </summary>
public static class SwordBeltScenarios
{
    public const string SwordModel = "Assets/Models/sword.obj";

    static T Sys<T>() where T : class => ScenarioApp.Sys<T>();

    /// <summary>Triangles in an OBJ file, over all its objects (each n-gon face is n - 2 triangles).</summary>
    public static int ObjTriangles(string path) =>
        File.ReadLines(path).Where(l => l.StartsWith("f ", StringComparison.Ordinal))
            .Sum(l => l.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length - 1 - 2);

    public static int ObjObjects(string path) => File.ReadLines(path).Count(l => l.StartsWith("o ", StringComparison.Ordinal));

    public static IEnumerator Run()
    {
        for (int i = 0; i < 5; i++) yield return null;
        var sp = Sys<SinglePlayerSystem>();
        bool playing = sp.Play("Arena");
        Report.Check("arena", playing, sp.LastError ?? "");
        if (!playing) yield break;
        // The kit goes on once each rig's skeleton is up (the mesh loads asynchronously).
        for (int i = 0; i < 120; i++) yield return null;

        var player = sp.PlayerEntity;
        Entity foe = Entity.Null, bug = Entity.Null;
        ScenarioApp.C.World.Query(new QueryDescription().WithAll<AiComponent, HandsComponent>(), (Entity e) =>
        {
            if (HandsComponent.UnarmedOf(e).Id == "Claws") { if (bug == Entity.Null) bug = e; }
            // The draw-only training dummy starts with a sword already in hand.
            else if (foe == Entity.Null && !e.Get<AiComponent>().DrawOnly) foe = e;
        });
        Report.Check("bodies", player != Entity.Null && foe != Entity.Null && bug != Entity.Null,
            $"player {player.Id}, foe {foe.Id}, bug {bug.Id}");
        if (player == Entity.Null || foe == Entity.Null) yield break;

        var inventory = Sys<InventorySystem>();
        var view = Sys<HeldWeaponViewSystem>();
        var combat = Sys<CombatActionSystem>();

        void CheckBody(string who, Entity e, bool guardZones)
        {
            // The belt: worn at the waist from the SwordBeltKit.
            var applied = inventory.AppliedTo(e);
            Entity belt = Entity.Null;
            bool worn = applied != null && applied.Inventory == "SwordBeltKit" && applied.PiecesBySocket.TryGetValue("Waist", out belt)
                        && belt.IsAlive() && belt.Has<ArmorPieceComponent>() && belt.Get<ArmorPieceComponent>().Name == "Sword belt";
            Report.Check($"{who}.belt", worn, applied == null ? "no kit applied" : $"kit {applied.Inventory}, pieces [{string.Join(", ", applied.PiecesBySocket.Keys)}], problems [{string.Join("; ", applied.Problems)}]");

            // The sword joined the loadout, but the body still starts with its fists.
            ref var l = ref e.Get<HandsComponent>();
            int slot = l.IndexOf("Sword");
            var held = combat.CurrentWeapon(e);
            Report.Check($"{who}.sword-carried", slot >= 0 && l.Current < 0 && held?.ID == "Fists",
                $"slots [{string.Join(", ", l.Ids())}], current {l.Current}, in hand {held?.ID ?? "none"}");
            if (slot < 0) return;

            // Sheathed on the right hip: placed in its holster within reach of the hips, on the body's right (-X).
            var placed = view.Placed(e).FirstOrDefault(p => p.Slot == slot);
            string where = "not placed";
            bool onHip = false;
            if (placed.Weapon == "Sword" && HolsterSystem.TryBone(e, "hips", out var hips))
            {
                var hipsPos = SkeletonHierarchy.ComputeWorldMatrix(hips).GetTranslation().ToFloat();
                var frame = PoseAuthoring.GetRigFrame(e);
                var local = Vector3.Transform(placed.Position - hipsPos, Quaternion.Inverse(frame.Rotation));
                float dist = local.Length();
                onHip = placed.Where == HeldWeaponViewSystem.Where.Holstered && dist < 0.45f && local.X < -0.05f;
                where = $"{placed.Where}, {dist.ToString("0.00", CultureInfo.InvariantCulture)} m from the hips at ({local.X:0.00}, {local.Y:0.00}, {local.Z:0.00}) rig";
            }
            Report.Check($"{who}.sword-on-hip", onHip, where);

            // Drawn from the sword model, every object of it.
            var drawn = view.Drawn(e, slot);
            uint meshId = drawn.Count == 1 && drawn[0].IsAlive() && drawn[0].Has<RenderMeshComponent>() ? drawn[0].Get<RenderMeshComponent>().MeshId : 0;
            var mesh = meshId != 0 ? Sys<VulkanMeshManager>().GetMesh(meshId) : null;
            int want = ObjTriangles(SwordModel) * 3;
            Report.Check($"{who}.sword-model", mesh != null && mesh.IndexCount == want,
                $"{drawn.Count} drawn entities, mesh {meshId}, {mesh?.IndexCount ?? 0} indices (all {ObjObjects(SwordModel)} objects of {SwordModel}: {want})");

            // The player still guards with the Atk_Guard key unarmed; the equipped humanoids with the guard zones.
            bool zones = e.Has<HolsterComponent>() && e.Get<HolsterComponent>().UnarmedGuardZones;
            Report.Check($"{who}.guard", zones == guardZones, $"unarmed guard zones {zones}");
        }

        CheckBody("player", player, guardZones: false);
        CheckBody("foe", foe, guardZones: true);

        if (bug != Entity.Null)
        {
            var applied = inventory.AppliedTo(bug);
            var l = bug.Get<HandsComponent>();
            Report.Check("bug.no-belt", applied == null && l.IndexOf("Sword") < 0,
                $"kit {applied?.Inventory ?? "none"}, slots [{string.Join(", ", l.Ids())}]");
        }
    }
}
