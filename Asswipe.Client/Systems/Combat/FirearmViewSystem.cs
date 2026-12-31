using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.Editor;
using Asswipe.Client.Systems.Hands;
using Asswipe.Client.Systems.Maps;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Animation;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Bones;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.IK;
using Asswipe.Shared.Components.Hands;
using Asswipe.Shared.Components.Inventory;
using Asswipe.Shared.Components.Mesh;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Player;
using Asswipe.Shared.Components.Weapons;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Extensions;
using Asswipe.Shared.Items;
using Asswipe.Shared.Prototypes.Combat;
using Asswipe.Shared.Systems.Weapons;
using Asswipe.Shared.Systems.Movement;
using Asswipe.Shared.Weapons;
using Silk.NET.Maths;

using Asswipe.Client.Systems.Inventory.CloseLook;
using Asswipe.Client.Systems.Weapons.Handling;

namespace Asswipe.Client.Systems.Combat;

/// <summary>
/// Blends the authored firearm grip into the sight line, then applies handling and recoil.
/// Both hands receive IK targets. The weapon itself remains attached to the solved palm.
///
/// The view and the hands are placed at the IkPriority stage of the pose evaluation, through
/// <see cref="HolsterSystem"/>'s handler (gun first, then holsters and guard zones, then a chosen wound press, which takes
/// its hands back). <see cref="Update"/> only adds the view component.
/// </summary>
public sealed class FirearmViewSystem : EntitySystem
{
    [Dependency] private MapBrushSystem _brushes = default!;
    [Dependency] private WeaponRigSystem _rigs = default!;

    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => 20;

    /// <summary>How long the off hand takes to a part that the mouse has taken (s).</summary>
    private const float TakeSeconds = 0.15f;

    /// <summary>Whoever is further than this (m) from where they were a frame ago was sent there, such as through a wormhole. The gun doesn't fly after them.</summary>
    public float Jump = 10f;
    public float RecoilStiffness = 260f;
    public float RecoilDamping = 22f;
    /// <summary>The longest step of the recoil spring (s).</summary>
    private const float RecoilStep = 1f / 60f;
    public Vector3 RecoilKick = new(0f, 0.25f, -1.6f);
    public float RiseKick = 9f;

    private static readonly QueryDescription Guns = new QueryDescription().WithAll<FirearmComponent, TransformComponent>();
    private static readonly QueryDescription AiShooters = new QueryDescription().WithAll<Asswipe.Shared.Components.AI.AiComponent, AimComponent, NaturalWeaponsComponent, TransformComponent>();
    private readonly List<Entity> _scratch = new();
    private readonly Dictionary<Entity, (Vector3D<double> Pos, Vector3 Vel)> _pointerFinger = new();
    private static readonly QueryDescription Released = new QueryDescription().WithAll<FirearmViewComponent>().WithNone<FirearmComponent>();

    /// <summary>Maximum distance (m) from the camera at which AI run full physical sight-aligned IK (preserves 300-bot perf).</summary>
    public float AiSightIkRange = 48f;

    public override void Update(float deltaTime)
    {
        var eye = Asswipe.Client.Context.RenderFrameContext.Eye;
        double aiRangeSq = (double)AiSightIkRange * AiSightIkRange;

        // A drop removes FirearmComponent before the next pose pass (keep AI views alive while AI are actively aiming).
        _scratch.Clear();
        Core.World.Query(in Released, (Entity e) =>
        {
            if (e.Has<Asswipe.Shared.Components.AI.AiComponent>() && e.Has<AimComponent>() && e.Get<AimComponent>().Aiming)
            {
                if (eye == default || !e.Has<TransformComponent>() || (e.Get<TransformComponent>().Position - eye).LengthSquared <= aiRangeSq)
                    return;
            }
            _scratch.Add(e);
        });
        foreach (var e in _scratch)
        {
            var view = e.Get<FirearmViewComponent>();
            if (view.HandsOverridden) ReleaseHands(e);
            RemoveComponent<FirearmViewComponent>(e);
            DestroyParts(view);
        }
        _scratch.Clear();
        Core.World.Query(in Guns, (Entity e) => _scratch.Add(e));
        foreach (var e in _scratch)
        {
            if (!e.IsAlive()) continue;
            if (!e.Has<FirearmViewComponent>()) AddComponent(e, new FirearmViewComponent());
        }

        // Give actively aiming AI within visual range a FirearmViewComponent so they physically aim down sights!
        _scratch.Clear();
        Core.World.Query(in AiShooters, (Entity e, ref AimComponent aim, ref TransformComponent t) =>
        {
            if (!aim.Aiming || e.Has<FirearmViewComponent>() || e.Has<FirearmComponent>() || e.Has<DeadComponent>()) return;
            if (eye != default && (t.Position - eye).LengthSquared > aiRangeSq) return;
            var held = new WeaponView(e).Held;
            if (held == Entity.Null || !held.Has<WeaponItemComponent>()) return;
            if (Proto.TryIndex<CombatWeaponPrototype>(held.Get<WeaponItemComponent>().Weapon)?.Kind == WeaponKind.Firearm)
                _scratch.Add(e);
        });
        foreach (var e in _scratch)
            if (e.IsAlive() && !e.Has<FirearmViewComponent>()) AddComponent(e, new FirearmViewComponent());
    }

    /// <summary>
    /// Places the drawn gun and claims the hands for it (or hides it and lets the hands go). Called per rig at the
    /// IkPriority stage by <see cref="HolsterSystem"/>, which places the holsters and guard zones right after it.
    /// </summary>
    public void PoseRig(Entity e, float deltaTime)
    {
        if (!e.Has<FirearmViewComponent>() || !e.Has<TransformComponent>()) return;
        float dt = Math.Clamp(deltaTime, 1e-4f, 0.1f);
        if (e.Has<FirearmComponent>())
        {
            e.Get<FirearmViewComponent>().AiAiming = false;
            Pose(e, dt);
        }
        else if (e.Has<Asswipe.Shared.Components.AI.AiComponent>())
        {
            PoseAi(e, dt);
        }
    }

    [Event]
    public void OnDeleted(ref EntityBeforeDeletedEvent ev)
    {
        if (!ev.Entity.Has<FirearmViewComponent>()) return;
        DestroyParts(ev.Entity.Get<FirearmViewComponent>());
    }

    private void DestroyParts(FirearmViewComponent v)
    {
        if (v.DefinedParts != null)
            foreach (var part in v.DefinedParts)
                if (SkeletonHierarchy.IsAlive(part)) DespawnEntity(part);
    }

    private void Pose(Entity e, float dt)
    {
        var f = e.Get<FirearmComponent>();
        var def = FirearmSystem.DefinitionFor(e, Proto);
        ref var v = ref e.Get<FirearmViewComponent>();
        var item = new WeaponView(e).Held;
        if (v.Item != item)
        {
            v.Item = item;
            v.FollowInitialized = false;
            v.AimFollowInitialized = false;
            v.KickOffset = v.KickVelocity = default;
            v.Rise = v.RiseVelocity = 0f;
            v.YawKick = v.YawKickVelocity = 0f;
            v.RollKick = v.RollKickVelocity = 0f;
        }
        EnsureDefinedParts(ref v, def);

        // Give both arms back to the body animation / ragdoll when dead, limp, unconscious, in pain, or meleeing.
        bool melee = e.Has<CombatActionComponent>() && e.Get<CombatActionComponent>().State is
            CombatActionState.Windup or CombatActionState.Active or CombatActionState.Recovery;
        bool deadOrLimp = e.Has<DeadComponent>() ||
            (e.Has<Asswipe.Shared.Components.Physics.RagdollComponent>() &&
             e.Get<Asswipe.Shared.Components.Physics.RagdollComponent>().Mode == Asswipe.Shared.Components.Physics.RagdollMode.Limp);
        v.FollowHand = f.Drawn && (melee || deadOrLimp || e.Has<NerveComponent>() &&
            e.Get<NerveComponent>() is { InPain: true } or { Unconscious: true });
        if (!f.Drawn || v.FollowHand)
        {
            v.SocketAimed = false;
            v.ShotsSeeded = false;
            v.KickOffset = v.KickVelocity = default;
            v.Rise = v.RiseVelocity = 0f;
            v.YawKick = v.YawKickVelocity = 0f;
            v.RollKick = v.RollKickVelocity = 0f;
            v.MuzzleRotation = default;
            Hide(v);
            if (v.HandsOverridden) { if (!melee) ReleaseHands(e); v.HandsOverridden = false; }
            v.FollowInitialized = false;
            v.AimFollowInitialized = false;
            v.Close = v.Reached = 0f;
            if (e.Has<AimComponent>()) e.Get<AimComponent>().OnSights = false;
            return;
        }

        var t = e.Get<TransformComponent>();
        // All of this is measured from the character, so that it is as exact far out as in the middle of the world.
        var from = t.Position;
        Vector3 body = Vector3.Zero;
        Vector3 up = Vector3.Transform(Vector3.UnitY, t.Rotation);
        Vector3 bodyFwd = Vector3.Transform(Vector3.UnitZ, t.Rotation);
        var aim = e.Has<AimComponent>() ? e.Get<AimComponent>() : default;
        Vector3 dir = aim.Initialized && aim.Direction.LengthSquared() > 0.5f ? Vector3.Normalize(aim.Direction) : bodyFwd;
        if (aim.Initialized && aim.Zoom > 0f && e.Has<CharacterRigComponent>())
            dir = CharacterRigSystem.AimForward(up, aim.Yaw, aim.Pitch);
        Vector3 right = Vector3.Cross(dir, up);
        right = right.LengthSquared() > 1e-6f ? Vector3.Normalize(right) : Vector3.Normalize(Vector3.Cross(bodyFwd, up));
        Vector3 gunUp = Vector3.Normalize(Vector3.Cross(right, dir));
        float ads = aim.Zoom;

        if (e.Has<AimComponent>()) e.Get<AimComponent>().OnSights = false;

        // ------------------------------------------------------------------ weapon weight & live one- vs two-handed grip
        var combatWeapon = item != Entity.Null && item.Has<WeaponItemComponent>()
            ? Proto.TryIndex<CombatWeaponPrototype>(item.Get<WeaponItemComponent>().Weapon)
            : null;
        var massInfo = FirearmRecoilModel.ResolveMass(def, combatWeapon);
        string hand = NaturalWeaponsComponent.HandBoneOf(e, def?.HandBone ?? "hand.R");
        string off = NaturalWeaponsComponent.HandBoneOf(e, def?.SupportBone ?? "hand.L");
        var other = InOffHand(e, def);
        HeldPartComponent? dragged = e.Has<HeldPartComponent>() ? e.Get<HeldPartComponent>() : null;
        bool inClinch = ClinchSystem.InClinch(e);
        bool offHandUsable = IsOffHandUsable(e, off);
        bool heldByBothHands = item != Entity.Null && HandsSystem.All(e).Count(h => HandsSystem.Valid(h) && HandsSystem.Held(h) == item) >= 2;
        bool offFreeBase = offHandUsable && !inClinch && !HandReachSystem.Busy(e) && other == Entity.Null;
        bool autoSupport = def?.Mechanism?.Hold.AutoSupport == true || heldByBothHands;
        bool twoHanded = !f.Busy && offFreeBase && v.Close <= 0.5f &&
            (dragged is { Part: HeldPartComponent.Support } || (dragged == null && autoSupport)) &&
            (v.Reached >= 0.85f || def?.Mechanism == null || heldByBothHands);
        float armStrength = ResolveArmStrength(e, hand, off, twoHanded);
        var handling = FirearmRecoilModel.ComputeHandling(massInfo.MassKg, massInfo.Inertia, twoHanded, armStrength);

        // ------------------------------------------------------------------ recoil spring (weapon-only; camera never kicks)
        if (v.ShotsSeeded && f.ShotsFired > v.SeenShots)
        {
            float adsScale = aim.Aiming ? f.AdsRecoilScale : 1f;
            uint h = (uint)f.ShotsFired * 2654435761u;
            float side = ((h >> 8) & 0xFFFF) / 65535f * 2f - 1f;
            float climb = 0.88f + 0.24f * (((h >> 3) & 0xFF) / 255f);
            Vector3 authoredKick = def?.Mechanism != null ? def.Function.Kick : RecoilKick;
            float authoredRise = def?.Mechanism != null ? def.Function.Rise : RiseKick;
            float oneHandMult = def?.Mechanism != null ? MathF.Max(2.2f, def.Mechanism.Hold.OneHandRecoil * 1.3f) : 2.4f;
            var impulse = FirearmRecoilModel.ComputeShotImpulse(
                authoredKick, authoredRise, f.RecoilPitch, f.RecoilYaw,
                in massInfo, twoHanded, adsScale, armStrength, side, climb, oneHandMult);
            v.KickVelocity += impulse.LinearVelocity;
            v.RiseVelocity += impulse.PitchVelocity;
            v.YawKickVelocity += impulse.YawVelocity;
            v.RollKickVelocity += impulse.RollVelocity;
        }
        v.SeenShots = f.ShotsFired;
        v.ShotsSeeded = true;
        // In short steps: over a long frame the spring would throw the gun further out each time instead of settling.
        int steps = Math.Max(1, (int)MathF.Ceiling(dt / RecoilStep));
        float stepH = dt / steps;
        for (int i = 0; i < steps; i++)
        {
            v.KickVelocity += (-handling.PosStiffness * v.KickOffset - handling.PosDamping * v.KickVelocity) * stepH;
            v.KickOffset += v.KickVelocity * stepH;
            v.RiseVelocity += (-handling.RotStiffness * v.Rise - handling.RotDamping * v.RiseVelocity) * stepH;
            v.Rise = Math.Clamp(v.Rise + v.RiseVelocity * stepH, -0.35f, 1.15f);
            v.YawKickVelocity += (-handling.RotStiffness * v.YawKick - handling.RotDamping * v.YawKickVelocity) * stepH;
            v.YawKick = Math.Clamp(v.YawKick + v.YawKickVelocity * stepH, -0.85f, 0.85f);
            v.RollKickVelocity += (-handling.RotStiffness * v.RollKick - handling.RotDamping * v.RollKickVelocity) * stepH;
            v.RollKick = Math.Clamp(v.RollKick + v.RollKickVelocity * stepH, -0.75f, 0.75f);
        }

        // ------------------------------------------------------------------ base pose (low ready -> sights)
        Vector3 grip;
        Quaternion look0;
        if (TryAimFromSockets(e, def, aim, from, dir, up, ads, ref v, out grip, out look0))
        {
            // Socket aim decides the weapon's frame: the handling steps below work in it.
            dir = Vector3.Transform(Vector3.UnitZ, look0);
            gunUp = Vector3.Transform(Vector3.UnitY, look0);
            right = Vector3.Normalize(Vector3.Cross(dir, gunUp));
            if (ads > 0f && e.Has<AimComponent>()) e.Get<AimComponent>().OnSights = true;
        }
        else
        {
            v.SocketAimed = false;
            grip = body + up * 1.25f + dir * 0.4f;
            look0 = LookRotation(dir, gunUp);
        }

        float close = RaiseToEyes(e, def, from, ref grip, ref look0);
        v.Close = close;
        if (close > 0f)
        {
            dir = Vector3.Transform(Vector3.UnitZ, look0);
            gunUp = Vector3.Transform(Vector3.UnitY, look0);
            right = Vector3.Normalize(Vector3.Cross(dir, gunUp));
        }

        // ------------------------------------------------------------------ handling steps
        float p = f.StepProgress;
        float bell = MathF.Sin(MathF.PI * p); // 0 -> 1 -> 0 over the step
        float cant = 0f, slideBack = f.SlideLocked ? 0.06f : 0f;
        Vector3 support = grip - right * 0.035f - gunUp * 0.03f; // two-handed grip
        Vector3 well = grip - gunUp * 0.11f;
        Vector3 pouch = body + up * 1.0f - right * 0.22f + bodyFwd * 0.05f;
        switch (f.Step)
        {
            case FirearmStep.EjectMagazine:
                cant = 0.5f * bell;
                support = Vector3.Lerp(support, well - gunUp * 0.05f, bell);
                break;
            case FirearmStep.InsertMagazine:
                cant = 0.35f * bell;
                support = p < 0.5f ? Vector3.Lerp(support, pouch, MathF.Sin(MathF.PI * p)) : Vector3.Lerp(pouch, well, (p - 0.5f) * 2f);
                break;
            case FirearmStep.RackSlide:
                cant = 0.25f * bell;
                slideBack = MathF.Max(slideBack, 0.07f * bell);
                support = grip + gunUp * 0.07f + dir * (0.02f - slideBack);
                break;
            case FirearmStep.SlideStop:
                slideBack = f.SlideLocked ? 0.06f * (1f - p) : 0.07f * p;
                support = grip + gunUp * 0.07f + dir * (0.02f - slideBack);
                break;
            case FirearmStep.PressCheck:
                slideBack = 0.02f * bell;
                support = grip + gunUp * 0.07f + dir * (0.02f - slideBack);
                break;
        }
        Quaternion? supportTurn = null;
        string supportHand = def?.FindSocket(WeaponSocketKind.SupportHand)?.Hand ?? string.Empty;
        // An off hand with something in it, or that reaches for something, leaves the gun alone, except to put a magazine in while the gun is up to the eyes.
        bool loads = close > 0f && def != null && other != Entity.Null && other.Has<MagazineItemComponent>() && other.Get<MagazineItemComponent>().Weapon == def.ID;
        float magDrop = 0f, hammer = f.HammerCocked ? 1f : 0f;
        if (def?.Mechanism is { } mechanism && _rigs.ModelOf(def) is { } model)
        {
            cant = mechanism.HandlingCant * MathF.PI / 180f * (f.Busy ? bell : 0f) * (1f - close);
            int bolt = mechanism.IndexOf(mechanism.Bolt);
            slideBack = bolt >= 0 && f.Mechanism is { } state && bolt < state.X.Length ? state.X[bolt] : 0f;
            supportHand = string.Empty;
            (support, supportTurn) = OffHand(e, def, mechanism, model,
                _rigs.PoseOf(e, e.Has<HeldFirearmComponent>() ? e.Get<HeldFirearmComponent>().Item : Entity.Null, def, model), f, grip, look0, pouch, loads, dragged);
        }
        else if (def != null)
        {
            // Weapon Editor definition: the off hand rests on SupportHand, and a handling step plays its bound action.
            Vector3 gripLocal = def.FindSocket(WeaponSocketKind.Grip)?.Position ?? Vector3.Zero;
            bool magBrace = v.MagWellBrace;
            Vector3 SocketWorld(string name, float slide)
            {
                if (string.Equals(name, "Pouch", StringComparison.OrdinalIgnoreCase)) return pouch;
                var sock = name.Length > 0 ? def.FindSocket(name)
                    : (magBrace ? def.FindSocket(WeaponSocketKind.Magazine) : null) ?? def.FindSocket(WeaponSocketKind.SupportHand);
                if (sock == null) return support;
                Vector3 local = sock.Position - gripLocal;
                if (sock.Kind == WeaponSocketKind.ActionHandle) local.Z -= slide; // the hand rides the slide
                return grip + Vector3.Transform(local, look0);
            }
            slideBack = f.SlideLocked ? 0.06f : 0f;
            cant = 0f;
            var restSupport = SocketWorld(string.Empty, 0f);
            support = restSupport;
            if (def.ActionFor(f.Step) is { } act)
            {
                var sample = WeaponActions.Sample(act, p * act.Duration);
                slideBack = MathF.Max(slideBack * (f.Step == FirearmStep.SlideStop ? 1f - p : 1f), sample.Slide);
                cant = sample.Cant * MathF.PI / 180f;
                magDrop = sample.Magazine;
                hammer = MathF.Max(hammer, sample.Hammer);
                support = Vector3.Lerp(SocketWorld(sample.SupportFrom, slideBack), SocketWorld(sample.SupportTo, slideBack), sample.SupportBlend);
            }
        }
        v.SlideBack = slideBack;

        // ------------------------------------------------------------------ procedural follow (mass-weighted) + recoil
        if ((v.FollowFrom - from).Length > Jump)
        {
            v.FollowInitialized = false;
            v.AimFollowInitialized = false;
        }
        if (v.FollowInitialized)
        {
            v.GripFollow.Shift((v.FollowFrom - from).ToFloat());
            if (MathF.Abs(v.GripFollowFrequency - handling.FollowFrequency) > 0.2f)
            {
                var curPos = v.GripFollow.Value;
                var curVel = v.GripFollow.Velocity;
                v.GripFollow = new SecondOrderDynamics(handling.FollowFrequency, handling.FollowDamping, handling.FollowResponse, curPos);
                v.GripFollow.Kick(curVel);
                v.GripFollowFrequency = handling.FollowFrequency;
            }
        }
        else
        {
            v.GripFollow = new SecondOrderDynamics(handling.FollowFrequency, handling.FollowDamping, handling.FollowResponse, grip);
            v.GripFollowFrequency = handling.FollowFrequency;
            v.FollowInitialized = true;
        }
        v.FollowFrom = from;
        float directLock = MathF.Max(close, ads * handling.AdsFollowBlend);
        Vector3 followed = Vector3.Lerp(v.GripFollow.Update(dt, grip), grip, directLock);
        followed += right * v.KickOffset.X + gunUp * v.KickOffset.Y + dir * v.KickOffset.Z;

        // John Wick / Gun-Fu close-quarters retention stance: in a clinch, pull the weapon back to chest retention
        // with a slight inward cant so the fighter can keep aiming and firing point-blank while grappling with their free hand.
        if (inClinch)
        {
            followed -= dir * 0.14f;
            cant += 18f * (MathF.PI / 180f);
        }

        // Mass-based rotational inertia: heavier firearms swing more deliberately onto the target aim line.
        if (!v.AimFollowInitialized || close > 0.9f)
        {
            v.AimFollowRotation = look0;
            v.AimFollowInitialized = true;
        }
        else
        {
            float turnAlpha = 1f - MathF.Exp(-handling.TurnSpeed * dt);
            if (ads > 0.01f) turnAlpha = Math.Clamp(turnAlpha + ads * 0.18f, 0f, 1f);
            v.AimFollowRotation = Quaternion.Normalize(Quaternion.Slerp(v.AimFollowRotation, look0, turnAlpha));
        }

        Quaternion look = v.AimFollowRotation;
        Quaternion weaponRecoil = Quaternion.Concatenate(
            Quaternion.Concatenate(
                Quaternion.CreateFromAxisAngle(Vector3.UnitZ, v.RollKick),
                Quaternion.CreateFromAxisAngle(Vector3.UnitX, -v.Rise)),
            Quaternion.CreateFromAxisAngle(Vector3.UnitY, v.YawKick));
        Quaternion rot = Quaternion.Normalize(Quaternion.Concatenate(
            Quaternion.Concatenate(Quaternion.CreateFromAxisAngle(Vector3.UnitZ, cant), weaponRecoil), look));
        (v.StillPosition, v.StillRotation) = (from + followed.ToDouble(), rot);
        if (e.Has<WeaponTugComponent>())
        {
            var tug = e.Get<WeaponTugComponent>();
            followed += Vector3.Transform(tug.Offset, rot) * close;
            rot = Quaternion.Normalize(Quaternion.Concatenate(Quaternion.Slerp(Quaternion.Identity, WeaponTug.Rotation(tug), close), rot));
        }
        support = followed + Vector3.Transform(support - grip, Quaternion.Concatenate(Quaternion.Inverse(look0), rot));
        v.GripPosition = from + followed.ToDouble();
        v.GripRotation = rot;
        v.SupportHand = from + support.ToDouble();

        var rearLocal = (def?.FindSocket(WeaponSocketKind.Sight) ?? def?.FindSocket(WeaponSocketKind.Muzzle))?.Position ?? Vector3.Zero;
        var rearOffset = rearLocal - (def?.FindSocket(WeaponSocketKind.Grip)?.Position ?? Vector3.Zero);
        var sightWay = SightWay(def);
        if (def != null && HasMirroredGrip(e, def))
        {
            rearOffset = WeaponPlacementSystem.FlipX(rearOffset);
            sightWay = WeaponPlacementSystem.FlipX(sightWay);
        }
        v.SightDirection = Vector3.Normalize(Vector3.Transform(sightWay, rot));
        v.SightPosition = v.GripPosition + Vector3.Transform(rearOffset, rot).ToDouble();

        v.MagazineDrop = magDrop;
        v.Hammer = hammer;
        // Held models are placed once the arm has been solved.
        if (def == null || v.Item == Entity.Null)
            PresentParts(e, ref v, def, f, slideBack, magDrop, hammer);

        // ------------------------------------------------------------------ hands
        var gripSocket = def?.FindSocket(WeaponSocketKind.Grip);
        bool bracing = !f.Busy && !loads && offHandUsable && !inClinch && (dragged is { Part: HeldPartComponent.Support } ||
            dragged == null && autoSupport);
        if (HandReachSystem.Busy(e))
        {
            var handlingReach = e.Get<HandReachComponent>();
            if (handlingReach.Grips!.Any(h => HandsSystem.Held(h) == item))
            {
                float k = handlingReach.Progress * handlingReach.Progress * (3f - 2f * handlingReach.Progress);
                var destination = handlingReach.SwitchingHands ? SideTarget(e, hand, up, bodyFwd) ?? v.GripPosition
                    : handlingReach.Target + (up * (handlingReach.Dropping ? HandReachSystem.Config(e).DropHeight : 0f)).ToDouble();
                v.GripPosition += (destination - v.GripPosition) * k;
                if (e.Has<AimComponent>()) e.Get<AimComponent>().OnSights = false;
            }
        }
        var gripTarget = v.GripPosition;

        GripEffector.SetHand(e, hand, gripTarget, def == null ? rot : CloseLookWeapon.HandTurn(e, def, rot), gripSocket?.Hand ?? string.Empty, rigidGrip: def != null);
        // The off hand is only on the gun while it does something there.
        bool offFree = offHandUsable && !inClinch && !(other != Entity.Null && !loads || HandReachSystem.Busy(e));
        bool wanted = f.Busy || dragged != null || offFree && (loads || autoSupport || def?.Mechanism == null);
        v.Reached = def?.Mechanism == null ? wanted ? 1f : 0f : Math.Clamp(v.Reached + (wanted ? dt : -dt) / TakeSeconds, 0f, 1f);
        var rest = SideTarget(e, off, up, bodyFwd);
        if (!wanted && (v.Reached <= 0f || !offFree))
        {
            v.Reached = 0f;
            if (offFree && rest is { } side) GripEffector.SetHand(e, off, side, Quaternion.Identity, positionOnly: true);
            v.HandsOverridden = true;
            return;
        }
        var offTurn = supportTurn is { } turned ? Quaternion.Normalize(Quaternion.Concatenate(turned, rot)) : SupportRotation(def, rot);
        if (wanted) (v.SupportAt, v.SupportTurn) = (Vector3.Transform((v.SupportHand - v.GripPosition).ToFloat(), Quaternion.Inverse(rot)), Quaternion.Normalize(Quaternion.Concatenate(offTurn, Quaternion.Inverse(rot))));
        else (v.SupportHand, offTurn) = (v.GripPosition + Vector3.Transform(v.SupportAt, rot).ToDouble(), Quaternion.Normalize(Quaternion.Concatenate(v.SupportTurn, rot)));
        // On its way between the body and the gun.
        if (v.Reached < 1f && HandSockets.TryWorld(e, off, string.Empty, out var now, out var nowTurn))
        {
            if (offFree && rest.HasValue) now = rest.Value;
            v.SupportHand = now + (v.SupportHand - now) * v.Reached;
            offTurn = Quaternion.Normalize(Quaternion.Slerp(nowTurn, offTurn, v.Reached));
        }
        // Diegetic lagging cursor-following next hand: when inspecting a gun closely (B), let the off-hand track the mouse
        // cursor with a natural damped spring lag whether empty or holding a magazine/attachment, ready to manipulate parts!
        if (v.Close > 0.5f && !HandReachSystem.BusyNonSwitch(e) && !f.Busy && dragged == null
            && e.Has<CombatMovementComponent>() && e.Get<CombatMovementComponent>().PlayerControlled
            && EditorViewport.TryMouseRay(out var rayOrigin, out var rayDir))
        {
            Vector3 planeNormal = Vector3.Normalize((rayOrigin - v.GripPosition).ToFloat());
            Vector3D<double> planePoint = v.GripPosition + (planeNormal * 0.045f).ToDouble();
            float denom = Vector3.Dot(rayDir, planeNormal);
            Vector3D<double> cursorWorld = planePoint;
            if (MathF.Abs(denom) > 1e-4f)
            {
                double hitT = Vector3D.Dot(planePoint - rayOrigin, planeNormal.ToDouble()) / denom;
                if (hitT > 0.05 && hitT < 3.0)
                    cursorWorld = rayOrigin + rayDir.ToDouble() * hitT;
            }
            // Clamp pointer reach around the weapon so the arm stays natural.
            Vector3 rel = (cursorWorld - v.GripPosition).ToFloat();
            float relLen = rel.Length();
            if (relLen > 0.28f) cursorWorld = v.GripPosition + (rel * (0.28f / relLen)).ToDouble();

            if (!_pointerFinger.TryGetValue(e, out var ptr) || (ptr.Pos - cursorWorld).Length > 1.0)
                ptr = (cursorWorld, Vector3.Zero);
            // Smooth damped spring lag behind cursor (190 stiffness, 22 damping)
            Vector3 err = (cursorWorld - ptr.Pos).ToFloat();
            ptr.Vel += (err * 190f - ptr.Vel * 22f) * dt;
            ptr.Pos += (ptr.Vel * dt).ToDouble();
            _pointerFinger[e] = ptr;

            var ptrTurn = Quaternion.Normalize(Quaternion.Concatenate(SupportRotation(def, rot), Quaternion.Identity));
            GripEffector.SetHand(e, off, ptr.Pos, ptrTurn, supportHand, rigidGrip: false, support: true);
            v.HandsOverridden = true;
            return;
        }
        _pointerFinger.Remove(e);

        var offTarget = v.SupportHand;
        var selected = dragged?.SupportName is { } name ? def?.FindSocket(name) : null;
        if (bracing && v.Reached >= 1f && def != null && (selected ?? def.FindSocket(WeaponSocketKind.SupportHand)) is { } brace)
        {
            // The palm attaches to the support socket in the final gun frame, including recoil.
            var offset = brace.Position - (gripSocket?.Position ?? Vector3.Zero);
            var turn = Unit(brace.Rotation);
            if (HasMirroredGrip(e, def))
            {
                offset = WeaponPlacementSystem.FlipX(offset);
                turn = WeaponPlacementSystem.FlipX(turn);
            }
            supportHand = brace.Hand;
            offTurn = Quaternion.Normalize(Quaternion.Concatenate(turn, rot));
            offTarget = v.SupportHand = v.GripPosition + Vector3.Transform(offset, rot).ToDouble();
        }
        GripEffector.SetHand(e, off, offTarget, offTurn, supportHand, rigidGrip: bracing && v.Reached >= 1f, support: true);
        v.HandsOverridden = true;
    }

    /// <summary>Brings the grip of a gun that is looked at closely up to the eyes. Returns how far up it is (0 to 1).</summary>
    private static float RaiseToEyes(Entity e, WeaponDefinitionPrototype? def, Vector3D<double> from, ref Vector3 grip, ref Quaternion look)
    {
        if (def == null || !CloseLookWeapon.TryGrip(e, def, out var at, out var turn, out float weight)) return 0f;
        grip = Vector3.Lerp(grip, (at - from).ToFloat(), weight);
        look = Quaternion.Normalize(Quaternion.Slerp(look, turn, weight));
        return weight;
    }

    /// <summary>What the off hand holds besides the gun.</summary>
    private static Entity InOffHand(Entity e, WeaponDefinitionPrototype? def)
    {
        string bone = NaturalWeaponsComponent.HandBoneOf(e, def?.SupportBone ?? "hand.L");
        foreach (var hand in HandsSystem.All(e))
            if (hand.Has<BoneComponent>() && hand.Get<BoneComponent>().BoneName == bone && HandsSystem.Held(hand) is var held && held != Entity.Null)
                return held == new WeaponView(e).Held ? Entity.Null : held;
        return Entity.Null;
    }

    private static bool IsOffHandUsable(Entity e, string offBone)
    {
        var hands = HandsSystem.All(e);
        if (hands.Length < 2) return false;
        foreach (var h in hands)
        {
            if (!h.Has<BoneComponent>() || h.Get<BoneComponent>().BoneName != offBone) continue;
            if (!HandsSystem.Valid(h) || HandsSystem.Holding(h)) return false;
            if (LimbConditionComponent.LimbOf(offBone) is { } limb && LimbConditionComponent.StrengthOf(e, limb) < 0.2f) return false;
            return true;
        }
        return false;
    }

    private static float ResolveArmStrength(Entity e, string handBone, string offBone, bool twoHanded)
    {
        float attr = AttributesComponent.StrengthOf(e);
        float primary = LimbConditionComponent.LimbOf(handBone) is { } pLimb ? LimbConditionComponent.StrengthOf(e, pLimb) : 1f;
        if (!twoHanded) return Math.Clamp(attr * primary, 0.35f, 2f);
        float support = LimbConditionComponent.LimbOf(offBone) is { } sLimb ? LimbConditionComponent.StrengthOf(e, sLimb) : 1f;
        return Math.Clamp(attr * (0.6f * primary + 0.4f * support), 0.35f, 2f);
    }

    /// <summary>
    /// Where the off hand is on a gun with working parts: on its way between two of the gun's sockets, which go with the parts they are on.
    /// It is where the arm's effector goes, whichever socket of the hand is on the gun; the turn is in the gun's frame.
    /// </summary>
    internal static (Vector3 At, Quaternion Turn) OffHand(Entity e, WeaponDefinitionPrototype def, WeaponMechanism mechanism, WeaponRigSystem.Model model,
        IReadOnlyDictionary<string, BonePose> pose, in FirearmComponent f, Vector3 grip, Quaternion look, Vector3 pouch, bool loads = false, HeldPartComponent? dragged = null)
    {
        Vector3 gripLocal = def.FindSocket(WeaponSocketKind.Grip)?.Position ?? Vector3.Zero;
        // In the left hand the holds on the gun are the mirror image of those in the right.
        bool lefty = NaturalWeaponsComponent.WieldsLeft(e);
        if (lefty) gripLocal = WeaponPlacementSystem.FlipX(gripLocal);
        Vector3 InWorld(Vector3 local) => grip + Vector3.Transform((lefty ? WeaponPlacementSystem.FlipX(local) : local) - gripLocal, look);
        var rest = dragged?.SupportName is { } selected ? def.FindSocket(selected) : def.FindSocket(WeaponSocketKind.SupportHand);
        bool loading = loads || f.ByHand;
        var state = f.Mechanism;
        (Vector3 At, Quaternion Turn) Place(WeaponSocketKind kind)
        {
            var socket = kind == WeaponSocketKind.Custom ? null : kind == WeaponSocketKind.SupportHand ? rest : def.FindSocket(kind) ?? rest;
            Vector3 at = pouch;
            var turn = rest?.Rotation ?? Quaternion.Identity;
            if (socket != null)
            {
                (at, turn) = model.Skeleton.Socket(socket, pose);
                at = InWorld(at);
            }
            else if (loading && def.FindSocket(WeaponSocketKind.MagazineGrip) is { } magazine)
            {
                // It is held as it is on its way out of the well.
                socket = magazine;
                (at, turn) = model.Skeleton.Socket(magazine, pose);
                at += mechanism.LoadFrom;
                int part = mechanism.IndexOf(mechanism.Magazine);
                if (part >= 0 && !mechanism.HasCylinder && state != null)
                    at += Vector3.Normalize(mechanism.Parts[part].Axis) * (mechanism.Parts[part].Travel - state.X[part]);
                at = InWorld(at);
            }
            var hand = at.ToDouble();
            turn = Quaternion.Concatenate(lefty ? WeaponPlacementSystem.FlipX(turn) : turn, look);
            HandSockets.ToEffector(e, NaturalWeaponsComponent.HandBoneOf(e, def.SupportBone), (socket ?? rest)?.Hand ?? string.Empty, ref hand, ref turn);
            return (hand.ToFloat(), Quaternion.Normalize(Quaternion.Concatenate(turn, Quaternion.Inverse(look))));
        }
        var (from, to, blend) = MechanismHandling.OffHand(f, mechanism);
        if (dragged is { } part && !f.Busy)
        {
            var was = Place(loads ? WeaponSocketKind.Custom : WeaponSocketKind.SupportHand);
            var kind = part.Part == mechanism.IndexOf(mechanism.Handle) ? WeaponSocketKind.ActionHandle : part.Part == mechanism.IndexOf(mechanism.Magazine) ? WeaponSocketKind.MagazineGrip : WeaponSocketKind.Custom;
            if (part.Part == HeldPartComponent.Support) return Place(WeaponSocketKind.SupportHand);
            if (kind == WeaponSocketKind.Custom) return was; // the thumb of the other hand
            var on = Place(kind);
            float there = Math.Clamp(part.Seconds / TakeSeconds, 0f, 1f);
            return (Vector3.Lerp(was.At, on.At, there), Quaternion.Slerp(was.Turn, on.Turn, there));
        }
        if (loads && !f.Busy) return Place(WeaponSocketKind.Custom);
        var a = Place(from);
        var b = Place(to);
        return (Vector3.Lerp(a.At, b.At, blend), Quaternion.Slerp(a.Turn, b.Turn, blend));
    }

    /// <summary>One cube per definition part (rebuilt when the weapon's definition changes or is re-saved).</summary>
    private void EnsureDefinedParts(ref FirearmViewComponent v, WeaponDefinitionPrototype? def)
    {
        string? id = def == null ? null : def.ID + "#" + def.Parts.Count + "#" + string.Join(",", def.Parts.Select(p => p.Color.GetHashCode()));
        if (v.DefinitionId == id && (def == null || v.DefinedParts?.Count == def.Parts.Count)) return;
        if (v.DefinedParts != null)
            foreach (var part in v.DefinedParts)
                if (SkeletonHierarchy.IsAlive(part)) DespawnEntity(part);
        v.DefinedParts = null;
        v.DefinitionId = id;
        if (def == null) return;
        v.DefinedParts = new List<Entity>(def.Parts.Count);
        foreach (var part in def.Parts) v.DefinedParts.Add(EnsurePart(Entity.Null, part.Color));
    }

    private Entity EnsurePart(Entity part, Vector4 color)
    {
        if (SkeletonHierarchy.IsAlive(part)) return part;
        part = SpawnEntity();
        AddComponent(part, new TransformComponent { Scale = Vector3.Zero });
        uint mesh = _brushes.CubeMesh(color);
        if (mesh != 0) AddComponent(part, new RenderMeshComponent { MeshId = mesh });
        return part;
    }

    private static void PlacePart(Entity part, in Vector3D<double> position, Quaternion rotation, Vector3 size, bool visible)
    {
        if (!SkeletonHierarchy.IsAlive(part)) return;
        ref var t = ref part.Get<TransformComponent>();
        t.Position = position;
        t.Rotation = rotation;
        t.Scale = visible ? size : Vector3.Zero;
        t.WorldMatrix = t.LocalMatrix;
    }

    private static void Hide(in FirearmViewComponent v)
    {
        if (v.DefinedParts == null) return;
        foreach (var part in v.DefinedParts)
        {
            if (!SkeletonHierarchy.IsAlive(part)) continue;
            ref var t = ref part.Get<TransformComponent>();
            t.Scale = Vector3.Zero;
            t.WorldMatrix = t.LocalMatrix;
        }
    }

    internal static void AnchorToHand(Entity e, WeaponDefinitionPrototype def, Vector3D<double> at, Quaternion turn, bool left)
    {
        ref var v = ref e.Get<FirearmViewComponent>();
        var grip = def.FindSocket(WeaponSocketKind.Grip);
        var local = Unit(grip?.Rotation);
        if (left) local = WeaponPlacementSystem.FlipX(local);
        var rotation = Quaternion.Normalize(Quaternion.Concatenate(Quaternion.Inverse(local), turn));
        if (!v.FollowHand && v.GripRotation.LengthSquared() > 1e-6f)
        {
            var change = rotation * Quaternion.Inverse(v.GripRotation);
            var support = at + Vector3.Transform((v.SupportHand - v.GripPosition).ToFloat(), change).ToDouble();
            v.SupportHand = support;
        }
        v.GripPosition = at;
        v.GripRotation = rotation;
        var rear = (def.FindSocket(WeaponSocketKind.Sight) ?? def.FindSocket(WeaponSocketKind.Muzzle))?.Position ?? Vector3.Zero;
        var offset = rear - (grip?.Position ?? Vector3.Zero);
        var sight = SightWay(def);
        v.SightPosition = at + Vector3.Transform(left ? WeaponPlacementSystem.FlipX(offset) : offset, rotation).ToDouble();
        v.SightDirection = Vector3.Transform(left ? WeaponPlacementSystem.FlipX(sight) : sight, rotation);
        if (e.Has<FirearmComponent>())
        {
            var f = e.Get<FirearmComponent>();
            if (v.FollowHand)
                PresentParts(e, ref v, def, f, f.SlideLocked ? 0.06f : 0f, 0f, f.HammerCocked ? 1f : 0f);
            else
                PresentParts(e, ref v, def, f, v.SlideBack, v.MagazineDrop, v.Hammer);
        }
        else
        {
            // AI sight-aimed firearm without full MechanismSimulation: still publish accurate world muzzle pose!
            var muzzle = def.FindSocket(WeaponSocketKind.Muzzle);
            if (muzzle != null)
            {
                Vector3 mOff = muzzle.Position - (grip?.Position ?? Vector3.Zero);
                Quaternion barrel = Unit(muzzle.Rotation);
                if (left)
                {
                    mOff = WeaponPlacementSystem.FlipX(mOff);
                    barrel = WeaponPlacementSystem.FlipX(barrel);
                }
                v.MuzzlePosition = at + Vector3.Transform(mOff, rotation).ToDouble();
                v.MuzzleRotation = Quaternion.Normalize(Quaternion.Concatenate(barrel, rotation));
            }
        }
    }

    /// <summary>
    /// Lightweight physical ADS posing for AI troopers: raises the firearm to their eye, lines up the rear-to-front
    /// sight vector onto their target vital point with realistic sway/recoil/inertia, claims both hands via IK, and
    /// publishes the true physical <see cref="FirearmViewComponent.SightDirection"/> and <see cref="FirearmViewComponent.MuzzlePosition"/>.
    /// </summary>
    private void PoseAi(Entity e, float dt)
    {
        ref var v = ref e.Get<FirearmViewComponent>();
        var item = new WeaponView(e).Held;
        var combatWeapon = SkeletonHierarchy.IsAlive(item) && item.Has<WeaponItemComponent>()
            ? Proto.TryIndex<CombatWeaponPrototype>(item.Get<WeaponItemComponent>().Weapon)
            : null;
        var def = combatWeapon?.Kind == WeaponKind.Firearm ? Proto.TryIndex<WeaponDefinitionPrototype>(combatWeapon.ID) : null;
        var aim = e.Has<AimComponent>() ? e.Get<AimComponent>() : default;

        bool melee = e.Has<CombatActionComponent>() && e.Get<CombatActionComponent>().State is
            CombatActionState.Windup or CombatActionState.Active or CombatActionState.Recovery or CombatActionState.Swapping or CombatActionState.Reloading;
        bool deadOrLimp = e.Has<DeadComponent>() ||
            (e.Has<Asswipe.Shared.Components.Physics.RagdollComponent>() &&
             e.Get<Asswipe.Shared.Components.Physics.RagdollComponent>().Mode == Asswipe.Shared.Components.Physics.RagdollMode.Limp);
        bool incapacitated = e.Has<NerveComponent>() && e.Get<NerveComponent>() is { Unconscious: true };

        if (def == null || item == Entity.Null || !aim.Aiming || !aim.Initialized || melee || deadOrLimp || incapacitated)
        {
            v.AiAiming = false;
            v.SocketAimed = false;
            v.FollowHand = false;
            v.MuzzleRotation = default;
            if (v.HandsOverridden) { if (!melee) ReleaseHands(e); v.HandsOverridden = false; }
            v.FollowInitialized = false;
            v.AimFollowInitialized = false;
            return;
        }

        if (v.Item != item)
        {
            v.Item = item;
            v.FollowInitialized = false;
            v.AimFollowInitialized = false;
            v.ShotsSeeded = false;
            v.KickOffset = v.KickVelocity = default;
            v.Rise = v.RiseVelocity = v.YawKick = v.YawKickVelocity = v.RollKick = v.RollKickVelocity = 0f;
        }

        v.AiAiming = true;
        v.FollowHand = false;

        var t = e.Get<TransformComponent>();
        var from = t.Position;
        Vector3 up = Vector3.Transform(Vector3.UnitY, t.Rotation);
        Vector3 bodyFwd = Vector3.Transform(Vector3.UnitZ, t.Rotation);
        Vector3 dir = aim.Direction.LengthSquared() > 0.5f ? Vector3.Normalize(aim.Direction) : bodyFwd;
        float ads = Math.Clamp(aim.Zoom, 0f, 1f);

        var massInfo = FirearmRecoilModel.ResolveMass(def, combatWeapon);
        string hand = NaturalWeaponsComponent.HandBoneOf(e, def.HandBone);
        string off = NaturalWeaponsComponent.HandBoneOf(e, def.SupportBone);
        bool inClinch = ClinchSystem.InClinch(e);
        bool offHandUsable = IsOffHandUsable(e, off);
        bool twoHanded = offHandUsable && !inClinch;
        float armStrength = ResolveArmStrength(e, hand, off, twoHanded);
        var handling = FirearmRecoilModel.ComputeHandling(massInfo.MassKg, massInfo.Inertia, twoHanded, armStrength);

        // Step physical recoil spring when AI fires a shot!
        if (v.ShotsSeeded && v.AiShotsFired > v.SeenShots)
        {
            uint h = (uint)v.AiShotsFired * 2654435761u ^ (uint)e.Id;
            float side = ((h >> 8) & 0xFFFF) / 65535f * 2f - 1f;
            float climb = 0.88f + 0.24f * (((h >> 3) & 0xFF) / 255f);
            Vector3 authoredKick = def.Mechanism != null ? def.Function.Kick : RecoilKick;
            float authoredRise = def.Mechanism != null ? def.Function.Rise : RiseKick;
            float oneHandMult = def.Mechanism != null ? MathF.Max(2.2f, def.Mechanism.Hold.OneHandRecoil * 1.3f) : 2.4f;
            var impulse = FirearmRecoilModel.ComputeShotImpulse(
                authoredKick, authoredRise, def.Function.RecoilPitch, def.Function.RecoilYaw,
                in massInfo, twoHanded, 0.75f, armStrength, side, climb, oneHandMult);
            v.KickVelocity += impulse.LinearVelocity;
            v.RiseVelocity += impulse.PitchVelocity;
            v.YawKickVelocity += impulse.YawVelocity;
            v.RollKickVelocity += impulse.RollVelocity;
        }
        v.SeenShots = v.AiShotsFired;
        v.ShotsSeeded = true;

        int steps = Math.Max(1, (int)MathF.Ceiling(dt / RecoilStep));
        float stepH = dt / steps;
        for (int i = 0; i < steps; i++)
        {
            v.KickVelocity += (-handling.PosStiffness * v.KickOffset - handling.PosDamping * v.KickVelocity) * stepH;
            v.KickOffset += v.KickVelocity * stepH;
            v.RiseVelocity += (-handling.RotStiffness * v.Rise - handling.RotDamping * v.RiseVelocity) * stepH;
            v.Rise = Math.Clamp(v.Rise + v.RiseVelocity * stepH, -0.35f, 1.15f);
            v.YawKickVelocity += (-handling.RotStiffness * v.YawKick - handling.RotDamping * v.YawKickVelocity) * stepH;
            v.YawKick = Math.Clamp(v.YawKick + v.YawKickVelocity * stepH, -0.85f, 0.85f);
            v.RollKickVelocity += (-handling.RotStiffness * v.RollKick - handling.RotDamping * v.RollKickVelocity) * stepH;
            v.RollKick = Math.Clamp(v.RollKick + v.RollKickVelocity * stepH, -0.75f, 0.75f);
        }

        // Organic breathing / movement / injury / broken-arm sight sway
        v.AiSwayPhase += dt * (1.7f + ((e.Id * 37) % 10) * 0.08f);
        float moveSpeed = e.Has<CombatMovementComponent>() ? e.Get<CombatMovementComponent>().Velocity.Length() : 0f;
        bool inPain = e.Has<NerveComponent>() && e.Get<NerveComponent>().InPain;
        float injurySway = MathF.Max(0f, 1f - armStrength) * 0.055f + (inPain ? 0.032f : 0f) + (!twoHanded ? 0.025f : 0f);
        float swayAmp = 0.008f + MathF.Min(0.022f, moveSpeed * 0.005f) + injurySway;
        float swayYaw = MathF.Sin(v.AiSwayPhase * 1.1f) * swayAmp + MathF.Sin(v.AiSwayPhase * 2.7f) * swayAmp * 0.35f;
        float swayPitch = MathF.Cos(v.AiSwayPhase * 0.85f) * swayAmp * 0.85f;

        Vector3 right = Vector3.Cross(dir, up);
        right = right.LengthSquared() > 1e-6f ? Vector3.Normalize(right) : Vector3.Normalize(Vector3.Cross(bodyFwd, up));
        Vector3 gunUp = Vector3.Normalize(Vector3.Cross(right, dir));

        Vector3 grip;
        Quaternion look0;
        if (TryAimFromSockets(e, def, aim, from, dir, up, ads, ref v, out grip, out look0))
        {
            dir = Vector3.Transform(Vector3.UnitZ, look0);
            gunUp = Vector3.Transform(Vector3.UnitY, look0);
            right = Vector3.Normalize(Vector3.Cross(dir, gunUp));
        }
        else
        {
            v.SocketAimed = false;
            grip = up * 1.38f + dir * 0.34f - right * 0.08f;
            look0 = LookRotation(dir, gunUp);
        }

        if ((v.FollowFrom - from).Length > Jump)
        {
            v.FollowInitialized = false;
            v.AimFollowInitialized = false;
        }
        if (v.FollowInitialized)
            v.GripFollow.Shift((v.FollowFrom - from).ToFloat());
        else
        {
            v.GripFollow = new SecondOrderDynamics(handling.FollowFrequency, handling.FollowDamping, handling.FollowResponse, grip);
            v.GripFollowFrequency = handling.FollowFrequency;
            v.FollowInitialized = true;
        }
        v.FollowFrom = from;
        Vector3 followed = Vector3.Lerp(v.GripFollow.Update(dt, grip), grip, ads * handling.AdsFollowBlend);
        followed += right * v.KickOffset.X + gunUp * v.KickOffset.Y + dir * v.KickOffset.Z;

        if (!v.AimFollowInitialized)
        {
            v.AimFollowRotation = look0;
            v.AimFollowInitialized = true;
        }
        else
        {
            // Smooth mass-weighted turn rate so heavy rifles visibly swing onto the vital target before firing!
            float turnAlpha = 1f - MathF.Exp(-handling.TurnSpeed * 0.72f * dt);
            v.AimFollowRotation = Quaternion.Normalize(Quaternion.Slerp(v.AimFollowRotation, look0, Math.Clamp(turnAlpha, 0f, 1f)));
        }

        Quaternion swayRot = Quaternion.Concatenate(
            Quaternion.CreateFromAxisAngle(Vector3.UnitX, swayPitch),
            Quaternion.CreateFromAxisAngle(Vector3.UnitY, swayYaw));
        Quaternion weaponRecoil = Quaternion.Concatenate(
            Quaternion.Concatenate(
                Quaternion.CreateFromAxisAngle(Vector3.UnitZ, v.RollKick),
                Quaternion.CreateFromAxisAngle(Vector3.UnitX, -v.Rise)),
            Quaternion.CreateFromAxisAngle(Vector3.UnitY, v.YawKick));
        Quaternion rot = Quaternion.Normalize(Quaternion.Concatenate(
            Quaternion.Concatenate(swayRot, weaponRecoil), v.AimFollowRotation));

        v.GripPosition = from + followed.ToDouble();
        v.GripRotation = rot;
        (v.StillPosition, v.StillRotation) = (v.GripPosition, rot);

        var gripSocket = def.FindSocket(WeaponSocketKind.Grip);
        Vector3 gripLocal = gripSocket?.Position ?? Vector3.Zero;
        bool mirrored = HasMirroredGrip(e, def);

        var rearLocal = (def.FindSocket(WeaponSocketKind.Sight) ?? def.FindSocket(WeaponSocketKind.Muzzle))?.Position ?? Vector3.Zero;
        Vector3 rearOffset = rearLocal - gripLocal;
        Vector3 sightWay = SightWay(def);
        if (mirrored)
        {
            rearOffset = WeaponPlacementSystem.FlipX(rearOffset);
            sightWay = WeaponPlacementSystem.FlipX(sightWay);
        }
        v.SightPosition = v.GripPosition + Vector3.Transform(rearOffset, rot).ToDouble();
        v.SightDirection = Vector3.Normalize(Vector3.Transform(sightWay, rot));

        var muzzle = def.FindSocket(WeaponSocketKind.Muzzle);
        if (muzzle != null)
        {
            Vector3 mOff = muzzle.Position - gripLocal;
            Quaternion barrel = Unit(muzzle.Rotation);
            if (mirrored)
            {
                mOff = WeaponPlacementSystem.FlipX(mOff);
                barrel = WeaponPlacementSystem.FlipX(barrel);
            }
            v.MuzzlePosition = v.GripPosition + Vector3.Transform(mOff, rot).ToDouble();
            v.MuzzleRotation = Quaternion.Normalize(Quaternion.Concatenate(barrel, rot));
        }

        GripEffector.SetHand(e, hand, v.GripPosition, CloseLookWeapon.HandTurn(e, def, rot), gripSocket?.Hand ?? string.Empty, rigidGrip: true);

        if (twoHanded && def.FindSocket(WeaponSocketKind.SupportHand) is { } brace)
        {
            Vector3 offset = brace.Position - gripLocal;
            Quaternion turn = Unit(brace.Rotation);
            if (mirrored)
            {
                offset = WeaponPlacementSystem.FlipX(offset);
                turn = WeaponPlacementSystem.FlipX(turn);
            }
            var offTurn = Quaternion.Normalize(Quaternion.Concatenate(turn, rot));
            var offTarget = v.SupportHand = v.GripPosition + Vector3.Transform(offset, rot).ToDouble();
            GripEffector.SetHand(e, off, offTarget, offTurn, brace.Hand, rigidGrip: true, support: true);
        }
        v.HandsOverridden = true;
    }

    // During melee the primary wrist is driven by the pose, including on a firearm.
    internal void SupportMelee(Entity e)
    {
        if (!e.Has<HeldPartComponent>() || e.Get<HeldPartComponent>() is not
            { Part: HeldPartComponent.Support, SupportName: { } name } hold ||
            !SkeletonHierarchy.IsAlive(hold.Item) || hold.Item != new WeaponView(e).Held ||
            HandReachSystem.Busy(e) || !Asswipe.Shared.Combat.ActRules.CanAct(e) ||
            e.Has<FirearmComponent>() && e.Has<FirearmViewComponent>() && !e.Get<FirearmViewComponent>().FollowHand ||
            Proto.TryIndex<WeaponDefinitionPrototype>(hold.Item.Get<WeaponItemComponent>().Weapon) is not { } def ||
            def.FindSocket(name) is not { Kind: WeaponSocketKind.SupportHand } socket) return;
        // Unified procedural combat owns two-handed & half-sword support hands on melee weapons directly.
        if (e.Has<CombatStyleComponent>() && Proto.TryIndex<CombatWeaponPrototype>(def.ID) is { IsRanged: false }) return;
        var grip = def.FindSocket(WeaponSocketKind.Grip);
        var hand = NaturalWeaponsComponent.HandBoneOf(e, def.HandBone);
        var off = NaturalWeaponsComponent.HandBoneOf(e, def.SupportBone);
        if (!HandSockets.TryWorld(e, hand, grip?.Hand ?? "", out var at, out var wrist)) return;
        bool left = NaturalWeaponsComponent.WieldsLeft(e);
        var on = Unit(grip?.Rotation);
        var holdTurn = Unit(socket.Rotation);
        var offset = socket.Position - (grip?.Position ?? Vector3.Zero);
        if (left)
        {
            on = WeaponPlacementSystem.FlipX(on);
            holdTurn = WeaponPlacementSystem.FlipX(holdTurn);
            offset = WeaponPlacementSystem.FlipX(offset);
        }
        var rotation = Quaternion.Normalize(Quaternion.Concatenate(Quaternion.Inverse(on), wrist));
        if (CloseLookWeapon.TryGrip(e, def, out var raised, out var look, out float weight))
        {
            at += (raised - at) * weight;
            rotation = Quaternion.Slerp(rotation, look, weight);
        }
        var target = at + Vector3.Transform(offset, rotation).ToDouble();
        var turn = Quaternion.Concatenate(holdTurn, rotation);
        float t = Math.Clamp(hold.Seconds / TakeSeconds, 0f, 1f);
        if (t < 1f && HandSockets.TryWorld(e, off, socket.Hand, out var start, out var startTurn))
        {
            target = start + (target - start) * t;
            turn = Quaternion.Slerp(startTurn, turn, t);
        }
        GripEffector.SetHand(e, off, target, turn, socket.Hand, rigidGrip: t >= 1f, support: true);
    }

    private static Vector3D<double>? SideTarget(Entity e, string hand, Vector3 up, Vector3 forward)
    {
        if (!HolsterSystem.TryBone(e, hand, out var wrist) || !SkeletonHierarchy.TryGetParent(wrist, out var forearm) ||
            !SkeletonHierarchy.TryGetParent(forearm, out var upper) || !TryArmReach(e, hand, out float length)) return null;
        var shoulder = SkeletonHierarchy.ComputeWorldMatrix(upper).GetTranslation();
        var outside = Vector3.Cross(up, forward) * (hand.EndsWith(".R", StringComparison.Ordinal) ? -1f : 1f);
        return shoulder + ((outside * 0.16f + forward * 0.07f - up * 0.92f) * length).ToDouble();
    }

    internal static bool HasMirroredGrip(Entity e, WeaponDefinitionPrototype def) =>
        WeaponPlacementSystem.HasSkeleton(def) && NaturalWeaponsComponent.WieldsLeft(e);

    private static void PresentParts(Entity e, ref FirearmViewComponent v, WeaponDefinitionPrototype? def,
        in FirearmComponent f, float slideBack, float magDrop, float hammer)
    {
        var from = v.GripPosition;
        var rot = v.GripRotation;
        // ------------------------------------------------------------------ parts
        v.MuzzleRotation = default;
        if (def != null && v.DefinedParts != null)
        {
            Vector3 gripLocal = def.FindSocket(WeaponSocketKind.Grip)?.Position ?? Vector3.Zero;
            for (int i = 0; i < def.Parts.Count && i < v.DefinedParts.Count; i++)
            {
                var part = def.Parts[i];
                Vector3 local = part.Position - gripLocal;
                bool visible = true;
                switch (part.Role)
                {
                    case WeaponPartRole.Slide: local.Z -= slideBack; break;
                    case WeaponPartRole.Magazine: local.Y -= magDrop; visible = f.MagazineInserted; break;
                    case WeaponPartRole.Hammer: local.Z -= 0.008f * hammer; break;
                }
                PlacePart(v.DefinedParts[i], from + Vector3.Transform(local, rot).ToDouble(), Quaternion.Normalize(Quaternion.Concatenate(part.Rotation, rot)), part.Size, visible);
            }
            var muzzle = def.FindSocket(WeaponSocketKind.Muzzle);
            if (muzzle == null) return;
            Vector3 offset = muzzle.Position - gripLocal;
            Quaternion barrel = Unit(muzzle.Rotation);
            if (HasMirroredGrip(e, def))
            {
                offset = WeaponPlacementSystem.FlipX(offset);
                barrel = WeaponPlacementSystem.FlipX(barrel);
            }
            v.MuzzlePosition = v.GripPosition + Vector3.Transform(offset, rot).ToDouble();
            v.MuzzleRotation = Quaternion.Normalize(Quaternion.Concatenate(barrel, rot));
        }
    }

    /// <summary>Sends a hand to a place on a weapon; <paramref name="socket"/> is the hand's own socket that goes there (empty: the fist's middle).</summary>
    internal static void ReleaseHands(Entity e)
    {
        if (!e.Has<FabrikChainSourceComponent>()) return;
        var chains = e.Get<FabrikChainSourceComponent>().Chains;
        if (chains == null) return;
        for (int i = 0; i < chains.Count; i++)
        {
            if (chains[i].EndEffectorBone is not ("hand.R" or "hand.L")) continue;
            var spec = chains[i];
            if (spec.Claimed && spec.RigidGrip) continue;
            spec.HasTargetRotation = false;
            spec.TargetIsSocket = false;
            chains[i] = spec;
        }
    }

    /// <summary>The off hand's grip: the SupportHand socket's rotation on the weapon when it has one, else the weapon's.</summary>
    private static Quaternion SupportRotation(WeaponDefinitionPrototype? def, Quaternion weapon)
    {
        var sock = def?.FindSocket(WeaponSocketKind.SupportHand);
        return sock == null ? weapon : Quaternion.Normalize(Quaternion.Concatenate(sock.Rotation, weapon));
    }

    /// <summary>The way along the line of sight in the weapon's frame: over the front sight, or as the Sight socket is turned.</summary>
    private static Vector3 SightWay(WeaponDefinitionPrototype? def)
    {
        var rear = def?.FindSocket(WeaponSocketKind.Sight);
        return rear != null && def!.FindSocket(WeaponSocketKind.FrontSight) is { } front && FabrikSolver.TryNormalize(front.Position - rear.Position, out var way)
            ? way : Vector3.Transform(Vector3.UnitZ, Unit(rear?.Rotation));
    }

    // The authored pose supplies the resting hand. ADS places the rear sight on
    // the head effector ray and maps the authored rear-to-front axis onto it.
    private static bool TryAimFromSockets(Entity e, WeaponDefinitionPrototype? def, in AimComponent aim,
        Vector3D<double> from, Vector3 dir, Vector3 up, float ads, ref FirearmViewComponent v,
        out Vector3 grip, out Quaternion rotation)
    {
        grip = default;
        rotation = Quaternion.Identity;
        if (def == null || !e.Has<AimSocketsComponent>()) return false;
        var sockets = e.Get<AimSocketsComponent>();
        var hand = NaturalWeaponsComponent.HandBoneOf(e, def.HandBone);
        var handle = def.FindSocket(WeaponSocketKind.Grip);
        if (!HandSockets.TryWorld(e, hand, handle?.Hand ?? string.Empty, out var palm, out var wrist)) return false;
        var handleTurn = Unit(handle?.Rotation);
        var rear = (def.FindSocket(WeaponSocketKind.Sight)?.Position ?? new Vector3(0f, 0.085f, -0.02f))
            - (handle?.Position ?? Vector3.Zero);
        var axis = SightWay(def);
        float sightDist = sockets.SightDistance;

        // When an optical scope is mounted on the weapon, recalculate the ADS sight centerline directly
        // through the scope's ocular axis (+OpticalAxisY) so the eye looks straight down the scope tube & reticle!
        if (SkeletonHierarchy.IsAlive(v.Item) &&
            WeaponPlacementSystem.TryGetAttachment(v.Item, WeaponAttachmentKind.Optic, out var optic) &&
            def.Sockets.FirstOrDefault(s => string.Equals(s.Name, optic.Socket, StringComparison.OrdinalIgnoreCase)) is { } opticSock)
        {
            Vector3 opticRear = opticSock.Position + optic.Offset + new Vector3(0f, optic.OpticalAxisY, optic.ReticleZOffset - 0.022f);
            rear = opticRear - (handle?.Position ?? Vector3.Zero);
            axis = Vector3.UnitZ;
            sightDist *= 0.72f; // tighter eye relief so the ocular lens fills the view cleanly
        }

        if (HasMirroredGrip(e, def))
        {
            handleTurn = WeaponPlacementSystem.FlipX(handleTurn);
            rear = WeaponPlacementSystem.FlipX(rear);
            axis = WeaponPlacementSystem.FlipX(axis);
        }

        Vector3D<double> head;
        if (aim.Initialized && e.Has<CharacterRigComponent>())
            head = SightedGripSystem.HeadTarget(e, e.Get<CharacterRigComponent>(), up,
                CharacterRigSystem.AimRotation(up, aim.Yaw, aim.Pitch));
        else if (!TrySocket(e, PoseAuthoring.GetRigFrame(e), sockets.Eye, out head)) return false;
        var line = SightedGripSystem.AimLine(aim, head, dir);
        var aligned = Quaternion.Normalize(LookRotation(line, up) * FabrikSolver.FromToRotation(axis, Vector3.UnitZ));
        var aimed = (head - from).ToFloat() + line * sightDist - Vector3.Transform(rear, aligned);
        float t = Math.Clamp(ads, 0f, 1f);
        grip = Vector3.Lerp((palm - from).ToFloat(), aimed, t);
        Vector3 bodyForward = Vector3.Transform(Vector3.UnitZ, e.Get<TransformComponent>().Rotation);
        Quaternion readyRot = SanitizeReadyRotation(Quaternion.Normalize(wrist * Quaternion.Inverse(handleTurn)), bodyForward, up);
        rotation = Quaternion.Normalize(Quaternion.Slerp(readyRot, aligned, t));
        v.SocketAimed = true;
        v.AimEye = head;
        v.AimLine = line;
        v.AimPoint = aim.Target;
        return true;
    }

    /// <summary>
    /// Guards low-ready firearm rotation against sideways/inverted wrist poses (e.g. mid-pickup from an AI's hand/holster,
    /// floor-drop rotation carryover, or unrotated Firearm_Stance wrists) so a held rifle always points cleanly forward
    /// instead of snapping off to the right of the screen.
    /// </summary>
    public static Quaternion SanitizeReadyRotation(Quaternion rawWeaponRot, Vector3 forwardRef, Vector3 up)
    {
        Vector3 fwd = Vector3.Transform(Vector3.UnitZ, rawWeaponRot);
        Vector3 flatRef = forwardRef - up * Vector3.Dot(forwardRef, up);
        flatRef = flatRef.LengthSquared() > 1e-6f ? Vector3.Normalize(flatRef) : Vector3.UnitZ;
        Vector3 right = Vector3.Cross(flatRef, up);
        right = right.LengthSquared() > 1e-6f ? Vector3.Normalize(right) : Vector3.UnitX;

        if (!float.IsFinite(fwd.X + fwd.Y + fwd.Z) || Vector3.Dot(fwd, flatRef) < 0.50f || MathF.Abs(Vector3.Dot(fwd, right)) > 0.65f)
        {
            Vector3 lowReadyDir = Vector3.Normalize(flatRef - up * 0.24f);
            return LookRotation(lowReadyDir, up);
        }
        return rawWeaponRot;
    }

    /// <summary>Shoulder to grip-socket length of an arm (upper arm + forearm + the hand's effector socket).</summary>
    internal static bool TryArmReach(Entity rig, string hand, out float reach)
    {
        reach = 0f;
        if (!HolsterSystem.TryBone(rig, hand, out var h) || !SkeletonHierarchy.TryGetParent(h, out var fore) || !SkeletonHierarchy.TryGetParent(fore, out var upper))
            return false;
        Vector3D<double> P(Entity b) => SkeletonHierarchy.ComputeWorldMatrix(b).GetTranslation();
        reach = (float)((P(upper) - P(fore)).Length + (P(fore) - P(h)).Length);
        if (rig.Has<FabrikChainSourceComponent>() && rig.Get<FabrikChainSourceComponent>().Chains is { } chains)
            foreach (var c in chains)
                if (c.EndEffectorBone == hand && c.HasEffectorSocket) { reach += c.EffectorSocketPosition.Length(); break; }
        return reach > 0.1f && float.IsFinite(reach);
    }

    private static Quaternion Unit(Quaternion? q) =>
        q is { } r && r.LengthSquared() > 1e-8f ? Quaternion.Normalize(r) : Quaternion.Identity;

    /// <summary>World position of a character socket (bone + rig-oriented offset).</summary>
    public static bool TrySocket(Entity rig, PoseAuthoring.RigFrame frame, CharacterSocket? socket, out Vector3D<double> position)
    {
        position = default;
        if (socket == null) return false;
        Vector3D<double> basePoint = frame.Origin;
        if (!string.IsNullOrWhiteSpace(socket.Bone))
        {
            if (!HolsterSystem.TryBone(rig, socket.Bone, out var bone)) return false;
            basePoint = SkeletonHierarchy.ComputeWorldMatrix(bone).GetTranslation();
        }
        position = basePoint + Vector3.Transform(socket.Offset, frame.Rotation).ToDouble();
        return double.IsFinite(position.X + position.Y + position.Z);
    }

    /// <summary>Rotation taking +Z to <paramref name="forward"/> and +Y toward <paramref name="up"/>.</summary>
    public static Quaternion LookRotation(Vector3 forward, Vector3 up)
    {
        Vector3 z = Vector3.Normalize(forward);
        Vector3 x = Vector3.Normalize(Vector3.Cross(up, z));
        Vector3 y = Vector3.Cross(z, x);
        var m = new Matrix4x4(x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, z.X, z.Y, z.Z, 0, 0, 0, 0, 1);
        return Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(m));
    }
}

