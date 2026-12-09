using Asswipe.Client.Engine.Actions;
using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.Movement;
using Asswipe.Client.Systems.UI.DevTools;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components.Networking;
using Asswipe.Shared.Components.UI;
using Asswipe.Shared.Components.Weapons;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Combat;
using Asswipe.Shared.Weapons;

namespace Asswipe.Client.Systems.Combat;

/// <summary>
/// Client side of <see cref="FirearmSystem"/>'s shots, plus the firearm HUD and console.
///
/// <list type="bullet">
/// <item><b>Hits</b>: a shot from a character this client owns outright (single player: no NetworkId) goes through
/// <see cref="DamageSystem.Fire"/> (bone colliders, armor, hit reactions). A networked character's shots are resolved by
/// the server, whose verdict (DeadComponent) replicates back, so nothing is applied here (no double damage).</item>
/// <item><b>HUD</b>: the FirearmHud widget (not a screen, so it never takes the keyboard) shows the local player's gun
/// state and the handling keys while the gun is drawn.</item>
/// <item><b>Console</b>: <c>gun</c> prints the state; <c>gun step &lt;Step&gt;</c> and <c>gun fire</c> work it.</item>
/// </list>
/// </summary>
public sealed class FirearmEffectsSystem : EntitySystem
{
    [Dependency] private DamageSystem _damage = default!;
    [Dependency] private AimCameraSystem _aimCamera = default!;
    [Dependency] private DevConsoleSystem _console = default!;

    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -60;

    private Entity _hud = Entity.Null, _hudState = Entity.Null;
    private static readonly QueryDescription Owned = new QueryDescription().WithAll<FirearmComponent, Asswipe.Shared.Components.Movement.CombatMovementComponent>();

    /// <summary>Last shots this client resolved locally (tests).</summary>
    public int LocalShotsResolved { get; private set; }
    public int LocalHits { get; private set; }
    public string HudText { get; private set; } = string.Empty;

    public override void RegisterSystem()
    {
        // Aim traces stop on characters' bone colliders, so the crosshair and the shot agree on what they hit.
        Core.CharacterQuery = (Vector3 o, Vector3 d, float max, Entity ignore, out float dist) =>
        {
            bool hit = _damage.Raycast(o.ToDouble(), d, max, out var h, ignore);
            dist = hit ? h.Distance : 0f;
            return hit;
        };

        _console.Commands.Register("gun", "gun [step <EjectMagazine|InsertMagazine|RackSlide|SlideStop|ToggleSafety|PressCheck|CockHammer> | fire]",
            "Show the local player's firearm, or work it from the console.", ctx =>
            {
                var e = LocalShooter();
                if (e == Entity.Null) { ctx.Error("No local character with a firearm."); return; }
                ref var f = ref e.Get<FirearmComponent>();
                if (ctx.Args.Length >= 2 && ctx.Args[0] == "step")
                {
                    if (!Enum.TryParse<FirearmStep>(ctx.Args[1], true, out var step) || step == FirearmStep.None) { ctx.Error($"Unknown step '{ctx.Args[1]}'."); return; }
                    f.Intent.Step = step;
                    ctx.Success($"Queued {step}.");
                    return;
                }
                if (ctx.Args.Length >= 1 && ctx.Args[0] == "fire") { f.Intent.Pull = true; ctx.Success("Trigger pulled."); return; }
                ctx.Print((f.Drawn ? "drawn | " : "holstered | ") + FirearmMechanics.Describe(f));
                ctx.Print($"shots {f.ShotsFired}, clicks {f.DryFires}, live rounds racked out {f.RoundsEjected}, total rounds {f.TotalRounds}");
            });
    }

    /// <summary>The player-controlled character with a firearm (the predicted one when connected).</summary>
    public Entity LocalShooter()
    {
        Entity found = Entity.Null;
        Core.World.Query(in Owned, (Entity e, ref Asswipe.Shared.Components.Movement.CombatMovementComponent m) =>
        {
            if (found != Entity.Null || !m.PlayerControlled) return;
            if (e.Has<NetworkIdComponent>() && !e.Has<Asswipe.Shared.Components.Player.PredictedLocallyComponent>()) return;
            found = e;
        });
        return found;
    }

    [Event]
    public void OnTrigger(ref FirearmTriggerEvent ev)
    {
        if (ev.Result != TriggerResult.Fired || Core.IsServer) return;
        if (!ev.Shooter.IsAlive() || ev.Shooter.Has<NetworkIdComponent>()) return; // the server resolves networked shots
        var ammo = Proto.TryIndex<AmmoPrototype>(ev.Ammo);
        if (ammo == null) return;
        float range = ev.Shooter.Has<FirearmComponent>() ? ev.Shooter.Get<FirearmComponent>().Range : 300f;
        // DamageSystem.Fire only sees characters: stop the round at the first wall.
        if (Core.WorldQuery.RaycastWorld(ev.Origin, ev.Direction, range, out var wall)) range = wall.Distance;
        var hits = _damage.Fire(ev.Origin.ToDouble(), ev.Direction, ammo.ToInput(), ev.Shooter, range);
        LocalShotsResolved++;
        LocalHits += hits.Count;
    }

    public override void Update(float deltaTime)
    {
        var e = LocalShooter();
        bool show = e != Entity.Null && e.Get<FirearmComponent>().Drawn && _aimCamera.Active;
        if (show && !SkeletonHierarchy.IsAlive(_hud))
        {
            _hud = Proto.SpawnWidget("FirearmHud", layer: 5);
            _hudState = Proto.FindWidget(_hud, "State");
            _hudKeys = Proto.FindWidget(_hud, "Keys");
            _keysRevision = -1;
        }
        if (!SkeletonHierarchy.IsAlive(_hud)) return;

        _hud.Get<WidgetComponent>().Visible = show;
        if (!show) return;
        var f = e.Get<FirearmComponent>();
        HudText = FirearmMechanics.Describe(f);
        if (SkeletonHierarchy.IsAlive(_hudState) && _hudState.Has<WidgetTextComponent>())
            _hudState.Get<WidgetTextComponent>().Text = HudText;
        if (_keysRevision != InputActions.Revision && SkeletonHierarchy.IsAlive(_hudKeys) && _hudKeys.Has<WidgetTextComponent>())
        {
            _keysRevision = InputActions.Revision;
            _hudKeys.Get<WidgetTextComponent>().Text = KeyHints();
        }
    }

    private Entity _hudKeys = Entity.Null;
    private int _keysRevision = -1;

    /// <summary>The HUD's key line, from the current bindings (Options > Controls).</summary>
    public static string KeyHints()
    {
        static string S(GameAction a) => InputActions.Short(a);
        return $"{S(GameAction.Attack)} fire | {S(GameAction.EjectMagazine)} drop mag | {S(GameAction.InsertMagazine)} insert mag | " +
               $"{S(GameAction.RackSlide)} rack | {S(GameAction.SlideStop)} slide stop | {S(GameAction.ToggleSafety)} safety | " +
               $"{S(GameAction.PressCheck)} press check | {S(GameAction.CockHammer)} cock | {S(GameAction.AimDownSights)} aim";
    }
}
