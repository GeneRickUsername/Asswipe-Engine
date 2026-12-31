using System.Collections;
using System.Numerics;
using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.Combat;
using Asswipe.Client.Systems.Inventory;
using Asswipe.Client.Systems.UI.Screens;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Weapons;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Combat;
using Asswipe.Shared.YAML;

namespace Asswipe.IntegrationTests.Scenarios;

/// <summary>The player carries the three guns, and draws, racks, fires and reloads each: the hands stay on the gun's sockets and its parts work.</summary>
[Scenario("gun-handling", Small = true)]
public static class GunHandlingScenarios
{
    static T Sys<T>() where T : class => ScenarioApp.Sys<T>();

    public static IEnumerator Run()
    {
        for (int i = 0; i < 5; i++) yield return null;
        var sp = Sys<SinglePlayerSystem>();
        bool playing = sp.PlayOnGround("Station");
        Report.Check("arena", playing, sp.LastError ?? "");
        if (!playing) yield break;
        for (int i = 0; i < 120; i++) yield return null;

        var player = sp.PlayerEntity;
        var inventory = Sys<InventorySystem>();
        inventory.Clear(player);
        var kit = inventory.Apply(player, "GunBeltKit");
        for (int i = 0; i < 30; i++) yield return null;
        var carried = new WeaponView(player).Ids().ToList();
        Report.Check("kit", kit is { Problems.Count: 0 } && new[] { "M1911", "ColtPython", "M16" }.All(carried.Contains), $"[{string.Join(", ", carried)}] {string.Join("; ", kit?.Problems ?? [])}");

        foreach (string id in new[] { "M16", "ColtPython", "M1911" })
        {
            var def = Sys<PrototypeManager>().TryIndex<WeaponDefinitionPrototype>(id)!;
            Sys<WieldSystem>().RequestDraw(player, id);
            for (int i = 0; i < 240 && !(player.Has<FirearmComponent>() && player.Get<FirearmComponent>().Drawn); i++) yield return null;
            for (int i = 0; i < 30; i++) yield return null;
            bool drawn = player.Has<FirearmComponent>() && player.Get<FirearmComponent>() is { Drawn: true, Mechanism: not null };
            Report.Check($"{id}.drawn", drawn);
            if (!drawn) continue;
            // The off hand supports the gun once it was put there.
            player.Add(new HeldPartComponent { Part = HeldPartComponent.Support, Stays = true, ButtonUp = true });
            for (int i = 0; i < 30; i++) yield return null;
            float grip = Off(player, def, WeaponSocketKind.Grip, def.HandBone), support = Off(player, def, WeaponSocketKind.SupportHand, def.SupportBone);
            Report.Check($"{id}.held", grip < 0.03f && support < 0.05f, $"palms {grip * 1000f:0} and {support * 1000f:0} mm from their sockets");

            bool revolver = def.Mechanism!.HasCylinder;
            var steps = revolver ? new[] { (FirearmStep.EjectMagazine, WeaponSocketKind.MagazineGrip), (FirearmStep.InsertMagazine, WeaponSocketKind.MagazineGrip) }
                : new[] { (FirearmStep.RackSlide, WeaponSocketKind.ActionHandle), (FirearmStep.EjectMagazine, WeaponSocketKind.MagazineGrip), (FirearmStep.InsertMagazine, WeaponSocketKind.MagazineGrip) };
            foreach (var (step, socket) in steps)
            {
                float nearest = float.MaxValue;
                player.Get<FirearmComponent>().Intent.Step = step;
                yield return null;
                yield return null;
                string refused = player.Get<FirearmComponent>().Refused ?? string.Empty;
                bool began = player.Get<FirearmComponent>().Step == step;
                for (int i = 0; i < 240 && player.Get<FirearmComponent>().Busy; i++)
                {
                    nearest = MathF.Min(nearest, Off(player, def, socket, def.SupportBone));
                    yield return null;
                }
                Report.Check($"{id}.{step}", began && nearest < 0.05f, $"began {began} {refused}, hand came within {nearest * 1000f:0} mm");
            }

            int shots = player.Get<FirearmComponent>().ShotsFired;
            for (int shot = 0; shot < 2; shot++)
            {
                player.Get<FirearmComponent>().Intent.Pull = true;
                for (int i = 0; i < 30; i++) yield return null;
            }
            var f = player.Get<FirearmComponent>();
            Report.Check($"{id}.fires", f.ShotsFired == shots + 2, $"{f.ShotsFired - shots} shots, chamber {f.Chamber}, {f.MagazineRounds} left");
            Sys<WieldSystem>().RequestStow(player);
            for (int i = 0; i < 240 && new WeaponView(player).Held != Entity.Null; i++) yield return null;
            yield return null; // the gun's state goes back to the item in the frame after
            yield return null;
            Report.Check($"{id}.stowed", new WeaponView(player).Held == Entity.Null && !player.Has<HeldFirearmComponent>());
        }
    }

    /// <summary>How far a hand's own socket is from the weapon's.</summary>
    private static float Off(Entity player, WeaponDefinitionPrototype def, WeaponSocketKind kind, string hand)
    {
        var item = new WeaponView(player).Held;
        var socket = def.FindSocket(kind);
        var rigs = Sys<WeaponRigSystem>();
        if (socket == null || rigs.ModelOf(def) is not { } model || !HandSockets.TryWorld(player, hand, socket.Hand, out var palm, out _)) return float.MaxValue;
        float off = float.MaxValue;
        ScenarioApp.C.World.Query(new QueryDescription().WithAll<WeaponModelComponent, TransformComponent>(), (Entity e) =>
        {
            if (e.Get<WeaponModelComponent>().Weapon != def.ID || e.Get<WeaponModelComponent>().Owner != player) return;
            var at = e.Get<TransformComponent>();
            var (local, _) = model.Skeleton.Socket(socket, rigs.PoseOf(player, item, def, model));
            off = MathF.Min(off, (Silk.NET.Maths.Vector3D.Transform(local.ToDouble(), at.WorldMatrix) - palm).ToFloat().Length());
        });
        return off;
    }
}
