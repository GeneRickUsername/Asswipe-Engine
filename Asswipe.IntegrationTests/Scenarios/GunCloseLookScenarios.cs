using Asswipe.Client.Systems.Building;
using Asswipe.Shared.Systems.Building;
using Asswipe.Shared.Data.Building;
using Asswipe.Shared.Components.Building;
using Asswipe.Client.Engine;
using System.Collections;
using System.Numerics;
using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.Combat;
using Asswipe.Client.Systems.Hands;
using Asswipe.Client.Systems.Inventory;
using Asswipe.Client.Systems.UI.Screens;
using Asswipe.Client.Systems.Weapons.Handling;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Inventory;
using Asswipe.Shared.Components.Player;
using Asswipe.Shared.Components.Weapons;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Items;
using Asswipe.Shared.Prototypes.Combat;
using Silk.NET.Input;
using Silk.NET.Maths;
using static Asswipe.IntegrationTests.Scenarios.ChipScenarios;
using static Asswipe.IntegrationTests.Scenarios.ScenarioApp;

namespace Asswipe.IntegrationTests.Scenarios;

/// <summary>Brings each gun up to the eyes with P, works its parts by dragging them, and puts magazines in.</summary>
[Scenario("gun-close-look", Small = true)]
public static class GunCloseLookScenarios
{
    public static IEnumerator Run()
    {
        for (int i = 0; i < 5; i++) yield return null;
        var sp = Sys<SinglePlayerSystem>();
        bool playing = sp.PlayOnGround("Station");
        for (int i = 0; i < 30; i++) yield return null;
        var player = sp.PlayerEntity;
        Report.Check("load", playing && player != Entity.Null, sp.LastError ?? "");
        if (player == Entity.Null) yield break;
        var inventory = Sys<InventorySystem>();
        inventory.Clear(player);
        var kit = inventory.Apply(player, "GunBeltKit");
        foreach (var _ in Wait(0.5f)) yield return null;
        Report.Check("kit", kit is { Problems.Count: 0 }, string.Join("; ", kit?.Problems ?? []));

        foreach (string id in new[] { "M1911", "AR15", "ColtPython" })
        {
            Sys<WieldSystem>().RequestDraw(player, id);
            for (float t = 0; t < 5f && !(new WeaponView(player) is var w && w.Held != Entity.Null && w.Held.Get<WeaponItemComponent>().Weapon == id && player.Has<FirearmComponent>() && player.Get<FirearmComponent>().Drawn); t += LastDelta) yield return null;
            foreach (var _ in Wait(0.5f)) yield return null;
            var gun = new WeaponView(player).Held;
            foreach (var _ in Press(Key.P)) yield return null;
            foreach (var _ in Wait(1.5f)) yield return null;
            Report.Check($"{id}.raised", CloseLookView.Active(player) && Drags.TryGun(player, out _, out _, out _, out _), $"looking {CloseLookView.Active(player)}");
            if (!CloseLookView.Active(player)) continue;
            var def = Sys<Asswipe.Shared.YAML.PrototypeManager>().TryIndex<WeaponDefinitionPrototype>(id)!;
            var m = def.Mechanism!;
            double grip = Gap(player, def.HandBone, "Palm", At(player, WeaponSocketKind.Grip)), brace = Gap(player, def.SupportBone, "Palm", At(player, WeaponSocketKind.SupportHand));
            Report.Check($"{id}.hands", grip < 0.05 && brace < 0.05, $"palms {grip * 1000:0} and {brace * 1000:0} mm from their sockets");

            if (m.HasCylinder)
            {
                foreach (var _ in Drag(player, m.IndexOf(m.Hammer), 1f)) yield return null;
                Report.Check($"{id}.cocked", X(player, m.Hammer) > 0.015f, $"hammer {X(player, m.Hammer) * 1000f:0.0} mm");
                foreach (var _ in Drag(player, m.IndexOf(m.Magazine), 1f)) yield return null;
                bool open = !player.Get<FirearmComponent>().MagazineInserted;
                foreach (var _ in Drag(player, m.IndexOf(m.Ejector), 1f)) yield return null;
                var chambers = player.Get<FirearmComponent>().Mechanism!.Chambers;
                Report.Check($"{id}.opened", open && chambers.All(c => c == ChamberState.Empty), $"open {open}, {string.Join(" ", chambers)}");
                foreach (var _ in Drag(player, m.IndexOf(m.Magazine), -1f)) yield return null;
                Report.Check($"{id}.closed", player.Get<FirearmComponent>().MagazineInserted, $"crane {X(player, m.Magazine) * 1000f:0.0} mm");
            }
            else
            {
                foreach (var _ in Drag(player, m.IndexOf(m.SelectorPart), -1f)) yield return null;
                bool safe = player.Get<FirearmComponent>().Safety;
                foreach (var _ in Drag(player, m.IndexOf(m.SelectorPart), 0.5f)) yield return null;
                Report.Check($"{id}.safety", safe && !player.Get<FirearmComponent>().Safety, $"on {safe}, then on {player.Get<FirearmComponent>().Safety}");
                foreach (var _ in Drag(player, m.IndexOf(m.Handle), 1f)) yield return null;
                Report.Check($"{id}.racked", player.Get<FirearmComponent>().Chamber == ChamberState.Live && X(player, m.Handle) < 0.001f, $"chamber {player.Get<FirearmComponent>().Chamber}, handle {X(player, m.Handle) * 1000f:0.0} mm");
                int rounds = player.Get<FirearmComponent>().MagazineRounds;
                foreach (var _ in Drag(player, m.IndexOf(m.Magazine), 1f)) yield return null;
                var taken = WeaponPartDragSystem.InOtherHand(player, gun);
                bool out_ = taken != Entity.Null && taken.Has<MagazineItemComponent>();
                Report.Check($"{id}.taken", out_ && !player.Get<FirearmComponent>().MagazineInserted && taken.Get<MagazineItemComponent>().Rounds == rounds, $"in hand {out_}, in the gun {player.Get<FirearmComponent>().MagazineInserted}, {player.Get<FirearmComponent>().MagazineRounds} of {rounds}");
                if (!out_) continue;
                foreach (var _ in Wait(0.5f)) yield return null;
                double off = Gap(player, def.SupportBone, "Palm", At(player, WeaponSocketKind.MagazineGrip));
                Report.Check($"{id}.waits", off < 0.05, $"the hand with the magazine {off * 1000:0} mm from under the well");
                foreach (var _ in Drag(player, m.IndexOf(m.Magazine), -1f)) yield return null;
                var f1 = player.Get<FirearmComponent>();
                Report.Check($"{id}.put-in", f1.MagazineInserted && f1.MagazineRounds == rounds && !taken.IsAlive() && WeaponPartDragSystem.InOtherHand(player, gun) == Entity.Null, $"in {f1.MagazineInserted}, {f1.MagazineRounds} of {rounds} rounds, item left {taken.IsAlive()}");
            }

            // One from elsewhere, with the gun's own still in.
            var spare = Spawn(m.HasCylinder ? "ColtPythonSpeedloader" : id + "Magazine");
            spare.Get<MagazineItemComponent>().Rounds = 4;
            foreach (var _ in Press(Key.P)) yield return null;
            foreach (var _ in Wait(0.5f)) yield return null;
            // The free hand takes it.
            Sys<HandsSystem>().SwitchHand(player);
            foreach (var _ in Hold(player, spare)) yield return null;
            foreach (var _ in Wait(0.5f)) yield return null;
            Sys<HandsSystem>().SwitchHand(player);
            foreach (var _ in Press(Key.P)) yield return null;
            foreach (var _ in Wait(1.5f)) yield return null;
            bool held = WeaponPartDragSystem.InOtherHand(player, gun) == spare;
            foreach (var _ in Click(player, WeaponSocketKind.Magazine)) yield return null;
            var f = player.Get<FirearmComponent>();
            int inside = f.MagazineRounds + (m.HasCylinder && f.Chamber == ChamberState.Live ? 1 : 0);
            Report.Check($"{id}.swapped", held && f.MagazineInserted && inside == 4 && !spare.IsAlive(), $"held {held}, in {f.MagazineInserted}, {inside} rounds, item left {spare.IsAlive()}, {f.Refused}");
            foreach (var _ in Press(Key.P)) yield return null;
            foreach (var _ in Wait(0.6f)) yield return null;
            Report.Check($"{id}.lowered", !CloseLookView.Active(player) && new WeaponView(player).Held == gun);
        }

        // A gun in the left hand is worked by the right.
        inventory.Clear(player);
        foreach (var _ in EmptyHands(player)) yield return null;
        Sys<HandsSystem>().SwitchHand(player);
        var lefty = Spawn("M1911Item");
        foreach (var _ in Hold(player, lefty)) yield return null;
        foreach (var _ in Wait(1f)) yield return null;
        foreach (var _ in Press(Key.P)) yield return null;
        foreach (var _ in Wait(1.5f)) yield return null;
        bool up = Drags.TryGun(player, out _, out var pistol, out _, out _);
        Report.Check("Left.raised", up && NaturalWeaponsComponent.WieldsLeft(player), $"looking {CloseLookView.Active(player)}, in the left hand {NaturalWeaponsComponent.WieldsLeft(player)}");
        if (up)
        {
            double off = Gap(player, "hand.L", "Palm", At(player, WeaponSocketKind.Grip)), other = Gap(player, "hand.R", "Palm", At(player, WeaponSocketKind.SupportHand));
            Report.Check("Left.hands", off < 0.05 && other < 0.05, $"palms {off * 1000:0} and {other * 1000:0} mm from their sockets");
            foreach (var _ in Drag(player, pistol.Mechanism!.IndexOf(pistol.Mechanism.Magazine), 1f)) yield return null;
            var right = Sys<HandsSystem>().HeldIn(player, left: false);
            Report.Check("Left.taken", right != Entity.Null && right.Has<MagazineItemComponent>(), $"in the gun {player.Get<FirearmComponent>().MagazineInserted}");
            // What the active hand has comes up, even beside a gun.
            Sys<HandsSystem>().SwitchHand(player);
            foreach (var _ in Wait(1f)) yield return null;
            bool lowered = !CloseLookView.Active(player);
            foreach (var _ in Press(Key.P)) yield return null;
            foreach (var _ in Wait(1.5f)) yield return null;
            Report.Check("Left.switched", lowered && CloseLookView.Active(player) && player.Get<LookingCloselyComponent>().Item == right, $"lowered {lowered}, looking {CloseLookView.Active(player)}");
            foreach (var _ in Press(Key.P)) yield return null;
        }

        // Things that say nothing about how they are looked at.
        foreach (string id in new[] { "KnifeItem", "SwordItem" })
        {
            foreach (var _ in EmptyHands(player)) yield return null;
            var thing = Spawn(id);
            foreach (var _ in Hold(player, thing)) yield return null;
            foreach (var _ in Wait(1f)) yield return null;
            foreach (var _ in Press(Key.P)) yield return null;
            foreach (var _ in Wait(1.5f)) yield return null;
            Vector3D<double> middle = default;
            bool looks = CloseLookView.Active(player);
            if (looks)
            {
                var look = thing.Get<CloseLookComponent>();
                if (id == "SwordItem")
                {
                    var placed = Sys<HeldWeaponViewSystem>().Placed(player).First(p => p.Where == HeldWeaponViewSystem.Where.InHand);
                    middle = placed.Position + Vector3.Transform(look.Center, placed.Rotation).ToDouble(); // drawn by its grip
                }
                else middle = SkeletonHierarchy.ComputeWorldMatrix(thing).GetTranslation();
            }
            Report.Check($"{id}.raised", looks && (MachineStandScenarios.Pixel(middle) - new Vector2(Input.FramebufferSize.X, Input.FramebufferSize.Y) / 2f).Length() < 40f, looks ? $"at {MachineStandScenarios.Pixel(middle)}" : "not looking");
        }
    }

    static IEnumerable EmptyHands(Entity player)
    {
        foreach (var item in HandsSystem.All(player).Select(HandsSystem.Held).Where(i => i != Entity.Null).Distinct().ToList())
        {
            Sys<HandsSystem>().LetGo(player, item);
            Sys<BuildingSystem>().DespawnEntity(item);
        }
        foreach (var _ in Wait(0.7f)) yield return null;
    }

    static WeaponPartDragSystem Drags => Sys<WeaponPartDragSystem>();

    static float X(Entity player, string part) =>
        player.Get<FirearmComponent>().Mechanism!.X[Sys<Asswipe.Shared.YAML.PrototypeManager>().TryIndex<WeaponDefinitionPrototype>(new WeaponView(player).Held.Get<WeaponItemComponent>().Weapon)!.Mechanism!.IndexOf(part)];

    static Vector3D<double> At(Entity player, WeaponSocketKind kind)
    {
        if (!Drags.TryGun(player, out var gun, out var def, out var origin, out var turn)) return default;
        var model = Sys<WeaponRigSystem>().ModelOf(def)!;
        var at = model.Skeleton.Socket(def.FindSocket(kind)!, Sys<WeaponRigSystem>().PoseOf(player, gun, def, model)).Position;
        // The left hand holds it as in a mirror.
        return origin + Vector3.Transform(NaturalWeaponsComponent.WieldsLeft(player) ? at * new Vector3(-1f, 1f, 1f) : at, turn).ToDouble();
    }

    static double Gap(Entity player, string hand, string socket, Vector3D<double> to) =>
        HandSockets.TryWorld(player, hand, socket, out var palm, out _) ? (palm - to).Length : double.MaxValue;

    /// <summary>Takes a part with the mouse and pulls it along by a share of its travel.</summary>
    static IEnumerable Drag(Entity player, int part, float share)
    {
        if (!Drags.TryGun(player, out var gun, out var def, out var origin, out var turn) || Drags.Parts(player, gun, def).Where(h => h.Part == part).ToList() is not [var handle])
        {
            Console.WriteLine($"No handle for part {part}");
            yield break;
        }
        float travel = def.Mechanism!.Parts[part].Travel * share * 1.05f;
        Vector2 Over(float along) => MachineStandScenarios.Pixel(origin + Vector3.Transform(handle.At + handle.Move * (travel * along), turn).ToDouble());
        Input.InjectCursor(Over(0f));
        yield return null;
        Input.InjectMouseButton(MouseButton.Left, true);
        yield return null;
        yield return null;
        for (int i = 1; i <= 12; i++)
        {
            Input.InjectCursor(Over(i / 12f));
            yield return null;
        }
        foreach (var _ in Wait(0.2f)) yield return null;
        Input.InjectMouseButton(MouseButton.Left, false);
        for (int i = 0; i < 5; i++) yield return null; // a long frame could be all of the wait
        foreach (var _ in Wait(0.4f)) yield return null;
    }

    /// <summary>Clicks a socket and waits for whatever that began.</summary>
    static IEnumerable Click(Entity player, WeaponSocketKind kind)
    {
        foreach (var _ in MachineStandScenarios.ClickOn(player, () => At(player, kind), Entity.Null)) yield return null;
        for (float t = 0; t < 5f && (player.Get<FirearmComponent>().Busy || player.Has<MagazineHandlingComponent>()); t += LastDelta) yield return null;
        foreach (var _ in Wait(0.2f)) yield return null;
    }
}
