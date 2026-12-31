using System.Numerics;
using Asswipe.Shared.Data.Wormholes;
using Asswipe.Shared.Systems.Wormholes;
using Arch.Core.Extensions;
using Asswipe.Client.Engine.Actions;
using Asswipe.Client.Systems.Audio;
using Asswipe.Client.Systems.Movement;
using Asswipe.Client.Systems.UI.DevTools;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components.Networking;
using Asswipe.Shared.Components.UI;
using Asswipe.Shared.Components.Weapons;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Combat;
using Asswipe.Shared.Systems.Weapons;
using Asswipe.Shared.Weapons;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Player;

namespace Asswipe.Client.Systems.Combat;

/// <summary>
/// Client side of <see cref="FirearmSystem"/>'s shots, plus the firearm HUD and console.
///
/// <list type="bullet">
/// <item><b>Hits</b>: every shot goes through <see cref="DamageSystem.Fire"/> (bone colliders, armor, hit reactions): this
/// player's own as it is fired, other players' when the server passes them on (RemoteShotSystem).</item>
/// <item><b>HUD</b>: the FirearmHud widget (not a screen, so it never takes the keyboard) shows the local player's gun
/// state and the handling keys while the gun is drawn.</item>
/// <item><b>Console</b>: <c>gun</c> prints the state; <c>gun step &lt;Step&gt;</c> and <c>gun fire</c> work it.</item>
/// </list>
/// </summary>
public sealed partial class FirearmEffectsSystem : EntitySystem
{
    [Dependency] private DamageSystem _damage = default!;
    [Dependency] private AimCameraSystem _aimCamera = default!;
    [Dependency] private DevConsoleSystem _console = default!;
    [Dependency] private WormholeSystem _wormholes = default!;
    [Dependency] private SoundSystem _sound = default!;

    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -60;

    private Entity _hud = Entity.Null, _hudState = Entity.Null;
    private static readonly QueryDescription Owned = new QueryDescription().WithAll<FirearmComponent, CombatMovementComponent>();

    /// <summary>Last shots this client resolved locally (tests).</summary>
    public int LocalShotsResolved { get; private set; }
    public int LocalHits { get; private set; }
    public string HudText { get; private set; } = string.Empty;

    public override void RegisterSystem()
    {
        // Aim traces stop on characters' bone colliders, so the crosshair and the shot agree on what they hit.
        Core.CharacterQuery = (Silk.NET.Maths.Vector3D<double> o, Vector3 d, float max, Entity ignore, out float dist) =>
        {
            bool hit = _damage.TraceShot(o, d, max, out var h, out _, ignore);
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
        Core.World.Query(in Owned, (Entity e, ref CombatMovementComponent m) =>
        {
            if (found != Entity.Null || !m.PlayerControlled) return;
            if (e.Has<NetworkIdComponent>() && !e.Has<PredictedLocallyComponent>()) return;
            found = e;
        });
        return found;
    }

    [Event]
    public void OnMechanismSound(ref MechanismSoundEvent ev)
    {
        if (Core.IsServer || !SkeletonHierarchy.IsAlive(ev.Shooter) || !ev.Shooter.Has<Asswipe.Shared.Components.TransformComponent>()) return;
        // Gate mechanical action audio to 22 m for 300-player scalability (distant gunfights only pay for muzzle reports).
        var pos = SoundSystem.PositionOf(ev.Shooter);
        if ((pos - _sound.Listener).LengthSquared > 22.0 * 22.0) return;
        (string id, float vol) = ev.Kind switch
        {
            MechanismEvent.BoltBack => ("BoltBack", 0.78f),
            MechanismEvent.BoltClosed => ("BoltClosed", 0.85f),
            MechanismEvent.BoltLocked => ("BoltLocked", 0.90f),
            MechanismEvent.Fed => ("RoundFeed", 0.65f),
            MechanismEvent.CaseOut or MechanismEvent.RoundOut => ("CaseEject", 0.55f),
            MechanismEvent.HammerCocked => ("HammerCock", 0.55f),
            MechanismEvent.TriggerReset => ("HammerCock", 0.35f),
            MechanismEvent.Jammed => ("BoltLocked", 0.95f),
            MechanismEvent.JamCleared => ("CaseEject", 0.72f),
            _ => (string.Empty, 0f)
        };
        if (id.Length > 0)
        {
            // Scale mechanical clack/slam volume dynamically by impact velocity & moving part mass.
            float speedScale = Math.Clamp(0.25f + (ev.Speed / 4.5f) * 0.75f, 0.18f, 1.15f);
            float massScale = Math.Clamp(0.85f + ev.Mass * 0.40f, 0.75f, 1.25f);
            float finalVol = Math.Clamp(vol * speedScale * massScale, 0.12f, 1.0f);
            _sound.PlayOn(ev.Shooter, id, finalVol);
        }
    }

    [Event]
    public void OnTrigger(ref FirearmTriggerEvent ev)
    {
        if (ev.Result != TriggerResult.Fired || Core.IsServer) return;
        if (!ev.Shooter.IsAlive()) return;
        var ammo = Proto.TryIndex<AmmoPrototype>(ev.Ammo);
        if (ammo == null) return;
        float range = ev.Shooter.Has<FirearmComponent>() ? ev.Shooter.Get<FirearmComponent>().Range : 300f;
        Launch(ev, ammo, range);
        LocalShotsResolved++;
    }

    public override void Update(float deltaTime)
    {
        float dt = Math.Clamp(deltaTime, 0f, 0.05f);
        AdvanceShots(dt);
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
        return $"{S(GameAction.Attack)} melee | {S(GameAction.AimDownSights)} + {S(GameAction.Attack)} fire | {S(GameAction.LookClosely)} look closely, then drag its parts with the mouse";
    }
}
