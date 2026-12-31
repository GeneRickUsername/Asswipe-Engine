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

        // V goes between third and first person, and the choice is kept.
        string kept = Asswipe.Client.Systems.Movement.ViewSettings.FilePath;
        Asswipe.Client.Systems.Movement.ViewSettings.FilePath = Path.Combine(Path.GetTempPath(), $"asswipe-view-{Guid.NewGuid():N}.yml");
        var view = Sys<Asswipe.Client.Systems.Movement.AimCameraSystem>();
        view.View.FirstPerson = false;
        float FromEyes() => (Vector3.Transform(CloseLookView.EyesOf(player, player.Get<CharacterRigComponent>()), player.Get<TransformComponent>().Rotation) -
            (player.Get<CharacterRigComponent>().Camera.Get<TransformComponent>().Position - player.Get<TransformComponent>().Position).ToFloat()).Length();
        foreach (var _ in Wait(0.5f)) yield return null;
        float third = FromEyes();
        foreach (var _ in Press(Key.V)) yield return null;
        foreach (var _ in Wait(1f)) yield return null;
        bool saved = Asswipe.Client.Systems.Movement.ViewSettings.Load(_ => { }).FirstPerson;
        Report.Check("first-person", third > 0.5f && FromEyes() < 0.05f && saved && view.Active, $"{third:0.00} m from the eyes, then {FromEyes():0.00}, saved {saved}");
        File.Delete(Asswipe.Client.Systems.Movement.ViewSettings.FilePath);
        Asswipe.Client.Systems.Movement.ViewSettings.FilePath = kept;

        foreach (string id in new[] { "M1911", "M16", "ColtPython" })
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
            double grip = Gap(player, def.HandBone, "Palm", At(player, WeaponSocketKind.Grip)), away = Gap(player, def.SupportBone, "Palm", At(player, WeaponSocketKind.SupportHand));
            double brace = double.MaxValue;
            foreach (var _ in Drag(player, HeldPartComponent.Support, 0f, () => brace = Gap(player, def.SupportBone, "Palm", At(player, WeaponSocketKind.SupportHand)), letGo: false)) yield return null;
            Report.Check($"{id}.free", away > 0.1, $"the free hand is {away * 1000:0} mm from the support");
            Report.Check($"{id}.hands", grip < 0.05 && brace < 0.05, $"palms {grip * 1000:0} and {brace * 1000:0} mm from their sockets");

            // Down with the hand still on it: the gun is held with both.
            foreach (var _ in Press(Key.P)) yield return null;
            foreach (var _ in Wait(1f)) yield return null;
            Input.InjectMouseButton(MouseButton.Left, false);
            foreach (var _ in Wait(0.5f)) yield return null;
            double low = Gap(player, def.SupportBone, "Palm", OnGun(player, def, WeaponSocketKind.SupportHand));
            Report.Check($"{id}.stays", !CloseLookView.Active(player) && player.Has<HeldPartComponent>() && low < 0.05, $"held {player.Has<HeldPartComponent>()}, palm {low * 1000:0} mm from the support");
            var aims = Sys<Asswipe.Client.Systems.Movement.AimCameraSystem>();
            aims.InjectedAds = true;
            foreach (var _ in Wait(1.5f)) yield return null;
            var camera = player.Get<CharacterRigComponent>().Camera.Get<TransformComponent>();
            Vector3 ahead = Vector3.Transform(-Vector3.UnitZ, camera.Rotation), toSight = (OnGun(player, def, WeaponSocketKind.Sight) - camera.Position).ToFloat();
            double fromEye = (camera.Position - player.Get<FirearmViewComponent>().AimEye).Length;
            float offLine = Vector3.Cross(ahead, toSight).Length(), before = Vector3.Dot(ahead, toSight);
            Report.Check($"{id}.sights", fromEye < 0.02 && offLine < 0.01f && before > 0.1f, $"the view is {fromEye * 1000:0} mm from the eye, the sight {offLine * 1000f:0} mm off its middle and {before * 1000f:0} mm away");
            // Third person: the dot is on what is looked at, and the gun swings onto it.
            var reticle = Sys<AimReticleSystem>();
            float hidden = reticle.Opacity;
            aims.View.FirstPerson = false;
            foreach (var _ in Wait(1f)) yield return null;
            float shown = reticle.Opacity, settled = (reticle.Circle - reticle.Dot).Length();
            aims.InjectedLook = new Vector2(120f, 0f);
            for (int i = 0; i < 3; i++) yield return null;
            float swinging = (reticle.Circle - reticle.Dot).Length();
            foreach (var _ in Wait(1.5f)) yield return null;
            float back = (reticle.Circle - reticle.Dot).Length();
            aims.InjectedAds = null;
            foreach (var _ in Wait(0.7f)) yield return null;
            Report.Check($"{id}.reticle", hidden == 0f && shown == 1f && settled < 3f && swinging > 3f && back < 3f && reticle.Opacity == 0f,
                $"opacity {hidden:0.0} in first person, {shown:0.0} in third, {reticle.Opacity:0.0} lowered; circle {settled:0.0} px off the dot, {swinging:0.0} turning, {back:0.0} after");
            aims.View.FirstPerson = true;
            foreach (var _ in Press(Key.P)) yield return null;
            foreach (var _ in Wait(1.5f)) yield return null;
            Report.Check($"{id}.let-go", CloseLookView.Active(player) && !player.Has<HeldPartComponent>());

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
                var pulled = new float[2];
                foreach (var _ in Drag(player, m.IndexOf(m.Handle), 2.2f, () => pulled[0] = Given(player))) yield return null;
                foreach (var _ in Wait(1f)) yield return null;
                pulled[1] = Given(player);
                Report.Check($"{id}.tugged", pulled[0] is > 0.02f and < 0.2f && pulled[1] < 0.002f, $"the gun gave way {pulled[0] * 1000f:0} mm, {pulled[1] * 1000f:0} after letting go");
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
            double off = Gap(player, "hand.L", "Palm", At(player, WeaponSocketKind.Grip));
            Report.Check("Left.hands", off < 0.05, $"palm {off * 1000:0} mm from its socket");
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
                    var placed = Sys<WeaponPlacementSystem>().Placed(player).First(p => p.Where == WeaponPlacementSystem.Where.InHand);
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

    /// <summary>A place on the gun in hand, up to the eyes or not.</summary>
    static Vector3D<double> OnGun(Entity player, WeaponDefinitionPrototype def, WeaponSocketKind kind)
    {
        var view = player.Get<FirearmViewComponent>();
        return view.GripPosition + Vector3.Transform(def.FindSocket(kind)!.Position - def.FindSocket(WeaponSocketKind.Grip)!.Position, view.GripRotation).ToDouble();
    }

    static double Gap(Entity player, string hand, string socket, Vector3D<double> to) =>
        HandSockets.TryWorld(player, hand, socket, out var palm, out _) ? (palm - to).Length : double.MaxValue;

    /// <summary>How far the gun is from where it would be without a hand pulling at its parts (m).</summary>
    static float Given(Entity player) => player.Get<FirearmViewComponent>() is var view ? (float)(view.GripPosition - view.StillPosition).Length : 0f;

    /// <summary>Takes a part with the mouse and pulls it along by a share of its travel.</summary>
    static IEnumerable Drag(Entity player, int part, float share, Action? atEnd = null, bool letGo = true)
    {
        if (!Drags.TryGun(player, out var gun, out var def, out var origin, out var turn) || Drags.Parts(player, gun, def).Where(h => h.Part == part).ToList() is not [var handle])
        {
            Console.WriteLine($"No handle for part {part}");
            yield break;
        }
        float travel = part >= 0 ? def.Mechanism!.Parts[part].Travel * share * 1.05f : share;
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
        foreach (var _ in Wait(atEnd == null ? 0.2f : 0.8f)) yield return null;
        atEnd?.Invoke();
        if (!letGo) yield break;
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
