using Asswipe.Client.Systems.Hands;
using Asswipe.Client.Systems.Animation;
using Asswipe.Shared.Components.Animation;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Events.Animation;
using Asswipe.Client.Systems.UI;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Hands;
using Asswipe.Shared.Components.Skills;
using Asswipe.Shared.Events.Body;
using Silk.NET.Maths;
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
[Scenario("sword-belt")]
public static class SwordBeltScenarios
{
    public const string SwordModel = "Assets/Models/sword.obj";

    static T Sys<T>() where T : class => ScenarioApp.Sys<T>();

    /// <summary>Triangles in an OBJ file, over all its objects (each n-gon face is n - 2 triangles).</summary>
    public static int ObjTriangles(string path) =>
        File.ReadLines(path).Where(l => l.StartsWith("f ", StringComparison.Ordinal))
            .Sum(l => l.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length - 1 - 2);

    public static int ObjObjects(string path) => File.ReadLines(path).Count(l => l.StartsWith("o ", StringComparison.Ordinal));

    private static void CheckLeftGuard(Entity player)
    {
        const string id = "Atk_1Sword_Guard";
        var evaluator = Sys<AnimationEvaluationSystem>();
        var rest = evaluator.GetRestPose(player)!;
        var frame = new PoseEvaluationEvent(player, 0f, PoseEvaluationStage.OverlayPose, Sys<PoseCache>(),
            new(rest), rest, null, evaluator.GetBakedPoses(player));
        var right = frame with { WorkingBones = new(rest) };
        var left = frame with { WorkingBones = new(rest), MirrorPoses = true };
        bool loaded = right.Blend(id, 1f) && left.Blend(id, 1f);
        var move = player.Get<CombatMovementComponent>();
        move.SquaredUp = true;
        var previous = player.Get<GuardPoseStateComponent>();
        var action = player.Get<CombatActionComponent>();
        player.Get<CombatActionComponent>().GuardPoseId = id;
        player.Get<CombatActionComponent>().GuardLegsId = null;
        player.Get<GuardPoseStateComponent>() = new GuardPoseStateComponent
        {
            Active = true, Weight = 1, Current = new GuardStance(id, null, true, false), Transition = 1
        };
        var guard = Sys<GuardAnimationSystem>();
        bool matches = true;
        float difference = 0;
        foreach (float fraction in new[] { 0f, 0.5f, 1f })
        {
            var tick = frame with { WorkingBones = new(rest), DeltaTime = fraction == 0 ? 0 : 0.25f };
            guard.PoseGuard(player, move, tick, false);
            foreach (string bone in new[] { "upper_arm.L", "forearm.L", "hand.L", "upper_arm.R", "forearm.R", "hand.R" })
            {
                var a = right.WorkingBones[bone].Rotation;
                var b = left.WorkingBones[bone].Rotation;
                difference = Math.Max(difference, 1f - Math.Abs(Quaternion.Dot(a, b)));
                var expected = Quaternion.Slerp(a, b, fraction);
                matches &= Math.Abs(Quaternion.Dot(tick.WorkingBones[bone].Rotation, expected)) > 0.9999f;
            }
        }
        player.Get<GuardPoseStateComponent>() = previous;
        player.Get<CombatActionComponent>() = action;
        Report.Check("guard.left-blend", loaded && difference > 0.001f && matches,
            $"loaded {loaded}, side difference {difference}, start/mid/end {matches}");
    }

    public static IEnumerator Run()
    {
        for (int i = 0; i < 5; i++) yield return null;
        var sp = Sys<SinglePlayerSystem>();
        bool playing = sp.PlayOnGround("Arena");
        Report.Check("arena", playing, sp.LastError ?? "");
        if (!playing) yield break;
        // The kit goes on once each rig's skeleton is up (the mesh loads asynchronously).
        for (int i = 0; i < 120; i++) yield return null;

        var player = sp.PlayerEntity;
        Entity foe = Entity.Null, bug = Entity.Null;
        ScenarioApp.C.World.Query(new QueryDescription().WithAll<AiComponent, NaturalWeaponsComponent>(), (Entity e) =>
        {
            if (NaturalWeaponsComponent.UnarmedOf(e).Id == "Claws") { if (bug == Entity.Null) bug = e; }
            // The draw-only training dummy starts with a sword already in hand.
            else if (foe == Entity.Null && !e.Get<AiComponent>().DrawOnly) foe = e;
        });
        Report.Check("bodies", player != Entity.Null && foe != Entity.Null && bug != Entity.Null,
            $"player {player.Id}, foe {foe.Id}, bug {bug.Id}");
        if (player == Entity.Null || foe == Entity.Null) yield break;

        var inventory = Sys<InventorySystem>();
        var view = Sys<WeaponPlacementSystem>();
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
            var l = new WeaponView(e);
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
                var hipsPos = SkeletonHierarchy.ComputeWorldMatrix(hips).GetTranslation();
                var frame = PoseAuthoring.GetRigFrame(e);
                var local = Vector3.Transform((placed.Position - hipsPos).ToFloat(), Quaternion.Inverse(frame.Rotation));
                float dist = local.Length();
                onHip = placed.Where == WeaponPlacementSystem.Where.Holstered && dist < 0.45f && local.X < -0.05f;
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
            var l = new WeaponView(bug);
            Report.Check("bug.no-belt", applied == null && l.IndexOf("Sword") < 0,
                $"kit {applied?.Inventory ?? "none"}, slots [{string.Join(", ", l.Ids())}]");
        }

        var hands = Sys<HandsSystem>();
        var right = HandsSystem.Active(player);
        bool switched = hands.SwitchHand(player) && NaturalWeaponsComponent.LeadsLeft(player) &&
            hands.SwitchHand(player) && HandsSystem.Active(player) == right;
        Report.Check("hands.empty-switch", switched, $"empty hand switching {switched}");
        var weapons = new WeaponView(player);
        var sword = weapons.ItemAt(weapons.IndexOf("Sword")) ?? Entity.Null;
        var socket = player.Get<HolsterComponent>().Slots.First(s => s.Storage.Item == sword);
        var wield = Sys<WieldSystem>();
        bool requested = wield.RequestDraw(player, "Sword");
        bool timed = false;
        for (int i = 0; i < 180 && weapons.Held == Entity.Null; i++)
        {
            yield return null;
            var action = player.Get<CombatActionComponent>();
            timed |= action.State == CombatActionState.Swapping && action.StateLength == 1f && socket.Storage.Item == sword;
        }
        bool drawn = weapons.Held == sword && socket.Storage.Item == Entity.Null &&
            SkeletonHierarchy.TryGetParent(sword, out var hand) && hand.Has<Asswipe.Shared.Components.Hands.HandComponent>();
        wield.RequestStow(player);
        bool stowTimed = false;
        for (int i = 0; i < 180 && weapons.Held != Entity.Null; i++)
        {
            yield return null;
            var action = player.Get<CombatActionComponent>();
            stowTimed |= action.State == CombatActionState.Swapping && action.StateLength == 1f && weapons.Held == sword;
        }
        Report.Check("belt.transfer", requested && timed && stowTimed && drawn && socket.Storage.Item == sword && weapons.Held == Entity.Null,
            $"request {requested}, draw timing {timed}, stow timing {stowTimed}, drawn {drawn}, stowed {socket.Storage.Item == sword}");

        var attached = Sys<AttachedPickupSystem>();
        var reach = Sys<HandReachSystem>();
        var picker = Sys<AltClickSystem>();
        var source = new PickupSource(player, Entity.Null, socket.Storage);
        var numbers = Sys<DamageNumberSystem>();
        bool OwnContest() => numbers.Active.Any(n => n.Target == player && n.Other == player &&
            n.Contest == Asswipe.Shared.Events.Roll.ContestKind.Skill);
        bool located = attached.Locate(source, sword, out var pos);
        var aim = picker.Resolve(player, pos + new Vector3D<double>(0, 2, 0), -Vector3.UnitY, true);
        bool started = HandReachSystem.Busy(player) && player.Get<HandReachComponent>().Duration == 1f;
        Report.Check("reach.no-guard", !ActRules.CanAct(player, ActKind.Guard) && ActRules.CanAct(player), "reaching stops the guard, not the body");
        for (int i = 0; i < 180 && HandReachSystem.Busy(player); i++) yield return null;
        Report.Check("belt.click", located && started && weapons.Held == sword && socket.Storage.Item == Entity.Null &&
            !OwnContest(), $"located {located}, started {started}, held {weapons.Held == sword}, {aim}");

        bool empty = hands.SwitchHand(player) && combat.CurrentWeapon(player)?.ID == "Fists";
        var left = HandsSystem.Active(player);
        var handPoint = SkeletonHierarchy.ComputeWorldMatrix(right).GetTranslation();
        string transfer = picker.Resolve(player, handPoint + new Vector3D<double>(0, 0, 2), -Vector3.UnitZ, true);
        bool pending = HandReachSystem.Busy(player) && HandsSystem.Held(right) == sword;
        for (int i = 0; i < 180 && HandReachSystem.Busy(player); i++) yield return null;
        bool leftBlade = Sys<BladeGeometrySystem>().TryBladeSegment(player, out _, out _, out _, out bool mirrored) && mirrored;
        bool passed = HandsSystem.Held(left) == sword && HandsSystem.Held(right) == Entity.Null &&
            SkeletonHierarchy.TryGetParent(sword, out var parent) && parent == left && combat.CurrentWeapon(player)?.ID == "Sword";
        Report.Check("hands.transfer", empty && pending && passed && leftBlade && !OwnContest(),
            $"empty {empty}, pending {pending}, transferred {passed}, blade {leftBlade}, {transfer}");
        CheckLeftGuard(player);
        // A nearby bare hand can contest the sword. Choose a seed where the active bonus reverses the outcome.
        var world = ScenarioApp.C.World;
        var thief = world.Create(new TransformComponent(), new HandsComponent(), new ActiveHandComponent(), new SkillsComponent());
        var palm = world.Create(new TransformComponent(), new HandComponent());
        var hierarchy = Sys<Asswipe.Client.Systems.EntityHierarchySystem>();
        hierarchy.AttachChild(thief, palm);
        thief.Add(new CombatActionComponent());
        thief.Get<SkillsComponent>().Skills["Pickpocket"] = 37;
        if (!player.Has<SkillsComponent>()) player.Add(new SkillsComponent());
        player.Get<SkillsComponent>().Skills["Observation"] = 24;
        var foeView = new WeaponView(foe);
        var otherSword = foeView.ItemAt(foeView.IndexOf("Sword")) ?? Entity.Null;
        var otherSlot = foe.Get<HolsterComponent>().Slots.First(s => s.Storage.Item == otherSword);
        var otherSource = new PickupSource(foe, Entity.Null, otherSlot.Storage);
        bool found = attached.Locate(otherSource, otherSword, out var beltPoint);
        var near = foe.Get<TransformComponent>().Position;
        thief.Get<TransformComponent>().Position = near;
        int beforeCancel = numbers.Popped;
        bool began = reach.Grab(thief, otherSword, otherSource);
        reach.Update(1f);
        thief.Get<TransformComponent>().Position = near + new Vector3D<double>(4, 0, 0);
        reach.Update(0.1f);
        bool cancelled = began && !HandReachSystem.Busy(thief) && numbers.Popped == beforeCancel &&
            otherSlot.Storage.Item == otherSword && thief.Get<CombatActionComponent>().Random.Draws == 0;
        Report.Check("belt.cancel", cancelled, $"began {began}, cancelled {cancelled}");
        thief.Get<TransformComponent>().Position = near;
        if (!foe.Has<SkillsComponent>()) foe.Add(new SkillsComponent());
        foe.Get<SkillsComponent>().Skills["Observation"] = 24;
        var expected = new SharedRandom(125);
        thief.Get<CombatActionComponent>().Random = expected;
        bool won = SkillRules.Opposed(ref expected, 37, 24, out int pick, out int observe);
        bool attempted = reach.Grab(thief, otherSword, otherSource);
        attempted &= thief.Get<HandReachComponent>().Duration == 2f;
        reach.Update(1f);
        reach.Update(0.1f);
        attempted &= numbers.Popped == beforeCancel && otherSlot.Storage.Item == otherSword;
        reach.Update(1f);
        reach.Update(0.01f);
        reach.Update(0.4f);
        bool correct = numbers.Active.Any(n => n.Target == thief && n.Other == foe &&
            n.FirstValue == pick && n.SecondValue == observe && n.HideSecond);
        Report.Check("belt.contest", found && attempted && correct && (HandsSystem.Held(palm) == otherSword) == won &&
            otherSlot.Storage.Item == (won ? Entity.Null : otherSword), $"found {found}, attempted {attempted}, totals {correct}, won {won}");
        if (won) Sys<HandsSystem>().LetGo(thief, otherSword);
        var primary = HandsSystem.Active(player);
        var grip = new PickupSource(player, primary, null);
        thief.Get<TransformComponent>().Position = player.Get<TransformComponent>().Position;
        bool Contest(bool win)
        {
            for (uint seed = 1; seed <= 500; seed++)
            {
                var stream = new SharedRandom(seed);
                if (SkillRules.Opposed(ref stream, 37, 24 + 20, out int a, out int b) != win || a <= b - 20) continue;
                thief.Get<CombatActionComponent>().Random = new SharedRandom(seed);
                if (!reach.Grab(thief, sword, grip)) return false;
                int popped = numbers.Popped;
                if (thief.Get<HandReachComponent>().Duration != 2f) return false;
                reach.Update(2f);
                if (numbers.Popped != popped || weapons.Held != sword) return false;
                reach.Update(0.01f);
                reach.Update(0.4f);
                if (win) return numbers.Popped == popped && thief.Get<CombatActionComponent>().Random.Draws == stream.Draws;
                return numbers.Popped == popped + 1 && numbers.Active.Any(n => n.Target == thief && n.Other == player &&
                    n.FirstValue == a && n.SecondValue == b && n.HideSecond);
            }
            return false;
        }
        bool defended = Contest(false) && weapons.Held == sword && HandsSystem.Held(palm) == Entity.Null;
        bool stolen = Contest(true) && weapons.Held == Entity.Null && HandsSystem.Held(palm) == sword &&
            SkeletonHierarchy.TryGetParent(sword, out var newParent) && newParent == palm;
        Report.Check("hands.contest", defended && stolen, $"defended {defended}, stolen {stolen}");
        var containers = ContainerScenarios.Run(player, thief, palm);
        while (containers.MoveNext()) yield return null;
    }
}
