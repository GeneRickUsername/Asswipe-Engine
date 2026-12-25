using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.Hands;
using Asswipe.Client.Systems.Maps;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Animation;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Bones;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.IK;
using Asswipe.Shared.Components.Inventory;
using Asswipe.Shared.Components.Mesh;
using Asswipe.Shared.Components.Player;
using Asswipe.Shared.Components.Weapons;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Extensions;
using Asswipe.Shared.Items;
using Asswipe.Shared.Prototypes.Combat;
using Asswipe.Shared.Systems.Weapons;
using Asswipe.Shared.Weapons;
using Silk.NET.Maths;

using Asswipe.Client.Systems.Inventory.CloseLook;
using Asswipe.Client.Systems.Weapons.Handling;

namespace Asswipe.Client.Systems.Combat;

/// <summary>
/// Puts the firearm in the character's hands: a weapon pose that follows the aim (low ready at the hip, raised to the eye
/// line when aiming down sights), procedural spring motion on top (a second-order follow that lags and settles when the
/// aim moves, and a damped recoil spring kicked by every shot), the handling steps acted out (the support hand goes to the
/// slide to rack or press-check, to the pouch and the magazine well to reload, the gun cants to drop a magazine), and the
/// arms' IK targets set to the grip and the support hand. The gun is three cube parts (frame, slide, magazine) so the
/// slide visibly locks back and the magazine leaves the well.
///
/// <para>It reads the replicated <see cref="FirearmComponent"/> and <see cref="AimComponent"/> only, so other players'
/// guns animate the same way (recoil from their ShotsFired count).</para>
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

    public float ShoulderHeight = 1.42f;
    public float ShoulderSide = 0.17f;
    /// <summary>Whoever is further than this (m) from where they were a frame ago was sent there, such as through a wormhole. The gun doesn't fly after them.</summary>
    public float Jump = 10f;
    public float RecoilStiffness = 260f;
    public float RecoilDamping = 22f;
    /// <summary>The longest step of the recoil spring (s).</summary>
    private const float RecoilStep = 1f / 60f;
    public Vector3 RecoilKick = new(0f, 0.25f, -1.6f);
    public float RiseKick = 9f;

    private static readonly QueryDescription Guns = new QueryDescription().WithAll<FirearmComponent, TransformComponent>();
    private readonly List<Entity> _scratch = new();
    private static readonly Vector4 FrameColor = new(0.12f, 0.12f, 0.13f, 1f);
    private static readonly Vector4 SlideColor = new(0.22f, 0.22f, 0.24f, 1f);
    private static readonly Vector4 MagColor = new(0.3f, 0.27f, 0.2f, 1f);

    [Dependency] private HandSettleSystem _settle = default!;

    public override void Update(float deltaTime)
    {
        float dt = Math.Clamp(deltaTime, 1e-4f, 0.1f);
        _scratch.Clear();
        Core.World.Query(in Guns, (Entity e) => _scratch.Add(e));
        foreach (var e in _scratch)
        {
            if (!e.IsAlive()) continue;
            if (!e.Has<FirearmViewComponent>()) AddComponent(e, new FirearmViewComponent());
        }
    }

    /// <summary>
    /// Places the drawn gun and claims the hands for it (or hides it and lets the hands go). Called per rig at the
    /// IkPriority stage by <see cref="HolsterSystem"/>, which places the holsters and guard zones right after it.
    /// </summary>
    public void PoseRig(Entity e, float deltaTime)
    {
        if (!e.Has<FirearmComponent>() || !e.Has<FirearmViewComponent>() || !e.Has<TransformComponent>()) return;
        Pose(e, Math.Clamp(deltaTime, 1e-4f, 0.1f));
    }

    [Event]
    public void OnDeleted(ref EntityBeforeDeletedEvent ev)
    {
        if (!ev.Entity.Has<FirearmViewComponent>()) return;
        var v = ev.Entity.Get<FirearmViewComponent>();
        foreach (var part in new[] { v.Frame, v.Slide, v.Magazine })
            if (SkeletonHierarchy.IsAlive(part)) DespawnEntity(part);
        if (v.DefinedParts != null)
            foreach (var part in v.DefinedParts)
                if (SkeletonHierarchy.IsAlive(part)) DespawnEntity(part);
    }

    private void Pose(Entity e, float dt)
    {
        var f = e.Get<FirearmComponent>();
        var def = FirearmSystem.DefinitionFor(e, Proto);
        ref var v = ref e.Get<FirearmViewComponent>();
        EnsureParts(ref v);
        EnsureDefinedParts(ref v, def);

        if (!f.Drawn)
        {
            Hide(v);
            if (v.HandsOverridden) { ReleaseHands(e); v.HandsOverridden = false; }
            v.FollowInitialized = v.SwingInitialized = false;
            v.Close = v.Reached = 0f;
            if (e.Has<AimComponent>()) e.Get<AimComponent>().OnSights = false;
            _settle.Release(e);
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
        Vector3 right = Vector3.Cross(dir, up);
        right = right.LengthSquared() > 1e-6f ? Vector3.Normalize(right) : Vector3.Normalize(Vector3.Cross(bodyFwd, up));
        Vector3 gunUp = Vector3.Normalize(Vector3.Cross(right, dir));
        float ads = aim.Zoom;

        if (e.Has<AimComponent>()) e.Get<AimComponent>().OnSights = false;

        // ------------------------------------------------------------------ recoil spring
        if (v.ShotsSeeded && f.ShotsFired > v.SeenShots)
        {
            float scale = (aim.Aiming ? 0.6f : 1f) * WeaponTug.Recoil(def, e.Has<HeldPartComponent>() ? e.Get<HeldPartComponent>() : null);
            v.KickVelocity += (def?.Mechanism != null ? def.Function.Kick : RecoilKick) * scale;
            v.RiseVelocity += (def?.Mechanism != null ? def.Function.Rise : RiseKick) * scale;
        }
        v.SeenShots = f.ShotsFired;
        v.ShotsSeeded = true;
        // In short steps: over a long frame the spring would throw the gun further out each time instead of settling.
        int steps = Math.Max(1, (int)MathF.Ceiling(dt / RecoilStep));
        float h = dt / steps;
        for (int i = 0; i < steps; i++)
        {
            v.KickVelocity += (-RecoilStiffness * v.KickOffset - RecoilDamping * v.KickVelocity) * h;
            v.KickOffset += v.KickVelocity * h;
            v.RiseVelocity += (-RecoilStiffness * v.Rise - RecoilDamping * v.RiseVelocity) * h;
            v.Rise += v.RiseVelocity * h;
        }

        // ------------------------------------------------------------------ base pose (low ready -> sights)
        Vector3 grip;
        Quaternion look0;
        if (TryAimFromSockets(e, def, aim, from, dir, up, right, gunUp, ads, ref v, dt, out grip, out look0))
        {
            // Socket aim decides the weapon's frame: the handling steps below work in it.
            dir = Vector3.Transform(Vector3.UnitZ, look0);
            gunUp = Vector3.Transform(Vector3.UnitY, look0);
            right = Vector3.Normalize(Vector3.Cross(dir, gunUp));
            if (e.Has<AimComponent>()) (e.Get<AimComponent>().OnSights, e.Get<AimComponent>().SightEye) = (true, (v.AimEye - t.Position).ToFloat());
        }
        else
        {
            v.SocketAimed = false;
            Vector3 shoulder = body + up * ShoulderHeight + right * ShoulderSide;
            Vector3 hip = shoulder + dir * 0.42f - up * 0.16f;
            Vector3 sights = shoulder + dir * 0.5f + up * 0.04f - right * ShoulderSide;
            grip = Vector3.Lerp(hip, sights, ads);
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
        var other = InOffHand(e, def);
        bool loads = close > 0f && def != null && other != Entity.Null && other.Has<MagazineItemComponent>() && other.Get<MagazineItemComponent>().Weapon == def.ID;
        HeldPartComponent? dragged = e.Has<HeldPartComponent>() ? e.Get<HeldPartComponent>() : null;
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
            Vector3 SocketWorld(string name, float slide)
            {
                if (string.Equals(name, "Pouch", StringComparison.OrdinalIgnoreCase)) return pouch;
                var sock = name.Length > 0 ? def.FindSocket(name) : def.FindSocket(WeaponSocketKind.SupportHand);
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

        // ------------------------------------------------------------------ procedural follow + recoil
        if ((v.FollowFrom - from).Length > Jump) v.FollowInitialized = false;
        if (v.FollowInitialized) v.GripFollow.Shift((v.FollowFrom - from).ToFloat());
        else { v.GripFollow = new SecondOrderDynamics(4.5f, 0.55f, 1.2f, grip); v.FollowInitialized = true; }
        v.FollowFrom = from;
        Vector3 followed = v.GripFollow.Update(dt, grip);
        followed += right * v.KickOffset.X + gunUp * v.KickOffset.Y + dir * v.KickOffset.Z;

        Quaternion look = look0;
        Quaternion rot = Quaternion.Normalize(Quaternion.Concatenate(
            Quaternion.Concatenate(Quaternion.CreateFromAxisAngle(Vector3.UnitZ, cant), Quaternion.CreateFromAxisAngle(Vector3.UnitX, -v.Rise * 0.08f)), look));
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
        v.SightDirection = Vector3.Normalize(Vector3.Transform(SightWay(def), rot));
        v.SightPosition = v.GripPosition + Vector3.Transform(rearLocal - (def?.FindSocket(WeaponSocketKind.Grip)?.Position ?? Vector3.Zero), rot).ToDouble();

        // ------------------------------------------------------------------ parts
        Vector3 fwdR = Vector3.Transform(Vector3.UnitZ, rot), upR = Vector3.Transform(Vector3.UnitY, rot);
        if (def != null && v.DefinedParts != null)
        {
            Hide(v with { DefinedParts = null });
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
                PlacePart(v.DefinedParts[i], from + (followed + Vector3.Transform(local, rot)).ToDouble(), Quaternion.Normalize(Quaternion.Concatenate(part.Rotation, rot)), part.Size, visible);
            }
            var muzzle = def.FindSocket(WeaponSocketKind.Muzzle);
            v.MuzzlePosition = from + (followed + Vector3.Transform((muzzle?.Position ?? new Vector3(0, 0.06f, 0.165f)) - gripLocal, rot)).ToDouble();
            v.MuzzleRotation = Quaternion.Normalize(Quaternion.Concatenate(muzzle?.Rotation ?? Quaternion.Identity, rot));
        }
        else
        {
            PlacePart(v.Frame, from + (followed + upR * 0.02f + fwdR * 0.06f).ToDouble(), rot, new Vector3(0.032f, 0.05f, 0.17f), true);
            PlacePart(v.Slide, from + (followed + upR * 0.06f + fwdR * (0.07f - slideBack)).ToDouble(), rot, new Vector3(0.03f, 0.032f, 0.19f), true);
            PlacePart(v.Magazine, from + (followed - upR * 0.04f + fwdR * 0.005f).ToDouble(), rot, new Vector3(0.024f, 0.11f, 0.035f), f.MagazineInserted);
            v.MuzzlePosition = from + (followed + upR * 0.06f + fwdR * 0.165f).ToDouble();
            v.MuzzleRotation = rot;
        }

        // ------------------------------------------------------------------ hands
        var gripSocket = def?.FindSocket(WeaponSocketKind.Grip);
        string hand = NaturalWeaponsComponent.HandBoneOf(e, def?.HandBone ?? "hand.R"), off = NaturalWeaponsComponent.HandBoneOf(e, def?.SupportBone ?? "hand.L");
        if (close <= 0f) _settle.Release(e);
        var gripTarget = v.GripPosition;
        if (close > 0f) gripTarget += _settle.Aim(e, false, hand, gripSocket?.Hand ?? string.Empty, v.GripPosition) * close;
        SetHand(e, hand, gripTarget, def == null ? rot : CloseLookWeapon.HandTurn(e, def, rot), gripSocket?.Hand ?? string.Empty);
        // The off hand is only on the gun while it does something there.
        bool offFree = !(other != Entity.Null && !loads || HandReachSystem.Busy(e));
        bool wanted = f.Busy || dragged != null || offFree && (loads || def?.Mechanism is not { Hold.AutoSupport: false });
        v.Reached = def?.Mechanism == null ? wanted ? 1f : 0f : Math.Clamp(v.Reached + (wanted ? dt : -dt) / TakeSeconds, 0f, 1f);
        if (!wanted && (v.Reached <= 0f || HandReachSystem.Busy(e))) { v.Reached = 0f; v.HandsOverridden = true; return; }
        var offTurn = supportTurn is { } turned ? Quaternion.Normalize(Quaternion.Concatenate(turned, rot)) : SupportRotation(def, rot);
        if (wanted) (v.SupportAt, v.SupportTurn) = (Vector3.Transform((v.SupportHand - v.GripPosition).ToFloat(), Quaternion.Inverse(rot)), Quaternion.Normalize(Quaternion.Concatenate(offTurn, Quaternion.Inverse(rot))));
        else (v.SupportHand, offTurn) = (v.GripPosition + Vector3.Transform(v.SupportAt, rot).ToDouble(), Quaternion.Normalize(Quaternion.Concatenate(v.SupportTurn, rot)));
        // On its way between the body and the gun.
        if (v.Reached < 1f && HandSockets.TryWorld(e, off, string.Empty, out var now, out var nowTurn))
        {
            v.SupportHand = now + (v.SupportHand - now) * v.Reached;
            offTurn = Quaternion.Normalize(Quaternion.Slerp(nowTurn, offTurn, v.Reached));
        }
        var offTarget = v.SupportHand;
        if (close > 0f && v.Reached >= 1f && def?.Mechanism is { } works)
        {
            bool handle = dragged is { } worked && worked.Part == works.IndexOf(works.Handle);
            string touching = def.FindSocket(handle ? WeaponSocketKind.ActionHandle : loads || dragged != null ? WeaponSocketKind.MagazineGrip : WeaponSocketKind.SupportHand)?.Hand ?? string.Empty;
            offTarget += _settle.Aim(e, true, off, touching, HandSockets.FromEffector(e, off, touching, v.SupportHand, offTurn)) * close;
        }
        SetHand(e, off, offTarget, offTurn, supportHand);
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
        if (lefty) gripLocal = HeldWeaponViewSystem.FlipX(gripLocal);
        Vector3 InWorld(Vector3 local) => grip + Vector3.Transform((lefty ? HeldWeaponViewSystem.FlipX(local) : local) - gripLocal, look);
        var rest = def.FindSocket(WeaponSocketKind.SupportHand);
        bool loading = loads || f.ByHand;
        var state = f.Mechanism;
        (Vector3 At, Quaternion Turn) Place(WeaponSocketKind kind)
        {
            var socket = kind == WeaponSocketKind.Custom ? null : def.FindSocket(kind) ?? rest;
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
            turn = Quaternion.Concatenate(lefty ? HeldWeaponViewSystem.FlipX(turn) : turn, look);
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

    private void EnsureParts(ref FirearmViewComponent v)
    {
        v.Frame = EnsurePart(v.Frame, FrameColor);
        v.Slide = EnsurePart(v.Slide, SlideColor);
        v.Magazine = EnsurePart(v.Magazine, MagColor);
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
        foreach (var part in new[] { v.Frame, v.Slide, v.Magazine }.Concat(v.DefinedParts ?? (IEnumerable<Entity>)Array.Empty<Entity>()))
        {
            if (!SkeletonHierarchy.IsAlive(part)) continue;
            ref var t = ref part.Get<TransformComponent>();
            t.Scale = Vector3.Zero;
            t.WorldMatrix = t.LocalMatrix;
        }
    }

    /// <summary>Sends a hand to a place on a weapon; <paramref name="socket"/> is the hand's own socket that goes there (empty: the fist's middle).</summary>
    internal static void SetHand(Entity e, string bone, Vector3D<double> position, Quaternion rotation, string socket = "")
    {
        HandSockets.ToEffector(e, bone, socket, ref position, ref rotation);
        if (!e.Has<FabrikChainSourceComponent>()) return;
        var chains = e.Get<FabrikChainSourceComponent>().Chains;
        if (chains == null) return;
        for (int i = 0; i < chains.Count; i++)
        {
            if (!string.Equals(chains[i].EndEffectorBone, bone, StringComparison.Ordinal)) continue;
            var spec = chains[i];
            spec.TargetPosition = position; spec.Claimed = true;
            // Full transform when the rig gives the hand a grip socket (the socket's +Z/+Y line up with the gun's), so the
            // hand turns with the weapon; otherwise position only and the hand keeps its animated rotation.
            bool full = spec.EffectorSocketRotation.LengthSquared() > 1e-8f;
            spec.TargetRotation = rotation;
            spec.HasTargetRotation = full;
            spec.TargetIsSocket = full;
            chains[i] = spec;
        }
    }

    internal static void ReleaseHands(Entity e)
    {
        if (!e.Has<FabrikChainSourceComponent>()) return;
        var chains = e.Get<FabrikChainSourceComponent>().Chains;
        if (chains == null) return;
        for (int i = 0; i < chains.Count; i++)
        {
            if (chains[i].EndEffectorBone is not ("hand.R" or "hand.L")) continue;
            var spec = chains[i];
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

    /// <summary>
    /// Places the weapon from the character's aim sockets: hip fire holds the grip at <see cref="AimSocketsComponent.HipGrip"/>
    /// from the shoulder socket and turns the weapon so its Muzzle socket points at the aim point; aiming down sights puts
    /// the Sight socket on the eye socket's line to the aim point and turns the sight along that line. The two blend by
    /// <paramref name="ads"/>. False when the character has no aim sockets or the bones are missing.
    /// </summary>
    private static bool TryAimFromSockets(Entity e, WeaponDefinitionPrototype? def, in AimComponent aim, Vector3D<double> from, Vector3 dir, Vector3 up,
        Vector3 right, Vector3 gunUp, float ads, ref FirearmViewComponent v, float dt, out Vector3 grip, out Quaternion rotation)
    {
        grip = default;
        rotation = Quaternion.Identity;
        if (!e.Has<AimSocketsComponent>()) return false;
        var sockets = e.Get<AimSocketsComponent>();
        var frame = PoseAuthoring.GetRigFrame(e);
        if (!TrySocket(e, frame, sockets.Shoulder, out var shoulderAt) || !TrySocket(e, frame, sockets.Eye, out var eyeAt)) return false;
        Vector3 shoulder = (shoulderAt - from).ToFloat(), eye = (eyeAt - from).ToFloat();

        Vector3 point = aim.Initialized && FabrikSolver.IsFinite((aim.Target - from).ToFloat()) ? (aim.Target - from).ToFloat() : eye + dir * 50f;
        float minConv = MathF.Max(0.5f, sockets.MinConvergence);
        if (Vector3.Dot(point - eye, dir) < minConv) point = eye + dir * minConv;

        Vector3 gripLocal = def?.FindSocket(WeaponSocketKind.Grip)?.Position ?? Vector3.Zero;
        var muzzle = def?.FindSocket(WeaponSocketKind.Muzzle);
        var sight = def?.FindSocket(WeaponSocketKind.Sight);
        Vector3 sightLocal = (sight?.Position ?? new Vector3(0f, 0.085f, -0.02f)) - gripLocal;
        Vector3 sightWay = SightWay(def);
        Quaternion sightInv = Quaternion.Inverse(FabrikSolver.FromToRotation(Vector3.UnitZ, sightWay));

        // A stock goes into the shoulder: how far out the grip is follows from where the butt is.
        var butt = def?.FindSocket(WeaponSocketKind.Shoulder);

        // Hip fire: grip from the shoulder, the sights' line (or the muzzle's) converged on the aim point (two passes: turning moves it).
        Vector3 lineLocal = sight != null ? sightLocal : (muzzle?.Position ?? new Vector3(0f, 0.06f, 0.165f)) - gripLocal;
        Quaternion lineInv = sight != null ? sightInv : Quaternion.Inverse(Unit(muzzle?.Rotation));
        Vector3 hipGrip = shoulder + right * sockets.HipGrip.X + gunUp * sockets.HipGrip.Y + dir * sockets.HipGrip.Z;
        if (butt != null) hipGrip += dir * (sockets.Pocket - (butt.Position - gripLocal).Z - sockets.HipGrip.Z);
        Quaternion hipRot = LookRotation(dir, gunUp);
        for (int pass = 0; pass < 2; pass++)
        {
            Vector3 lineFrom = hipGrip + Vector3.Transform(lineLocal, hipRot);
            if (!FabrikSolver.TryNormalize(point - lineFrom, out var toPoint)) break;
            hipRot = Quaternion.Normalize(Quaternion.Concatenate(lineInv, LookRotation(toPoint, up)));
        }

        // Aiming down sights: the sight on the eye line.
        if (!FabrikSolver.TryNormalize(point - eye, out var sightLine)) sightLine = dir;
        Quaternion adsRot = Quaternion.Normalize(Quaternion.Concatenate(sightInv, LookRotation(sightLine, up)));
        Vector3 sightOffset = Vector3.Transform(sightLocal, adsRot);
        float sightDistance = sockets.SightDistance;
        // Bring the weapon back along the eye line when the firing arm can't reach that far out.
        if (butt != null)
            sightDistance = Vector3.Dot(shoulder - eye, sightLine) + sockets.Pocket - Vector3.Dot(Vector3.Transform(butt.Position - gripLocal - sightLocal, adsRot), sightLine);
        else if (TryArmReach(e, NaturalWeaponsComponent.HandBoneOf(e, def?.HandBone ?? "hand.R"), out float reach))
        {
            reach *= Math.Clamp(sockets.ReachUse, 0.5f, 1f);
            Vector3 c = eye - sightOffset - shoulder;
            float b = Vector3.Dot(c, sightLine), cc = c.LengthSquared() - reach * reach;
            float disc = b * b - cc;
            if (disc >= 0f) sightDistance = MathF.Min(sightDistance, MathF.Max(0.1f, -b + MathF.Sqrt(disc)));
        }
        Vector3 adsGrip = eye + sightLine * sightDistance - sightOffset;

        float t = Math.Clamp(ads, 0f, 1f);
        grip = Vector3.Lerp(hipGrip, adsGrip, t);
        rotation = Quaternion.Normalize(Quaternion.Slerp(hipRot, adsRot, t));
        if (!FabrikSolver.IsFinite(grip)) return false;
        // The whole gun swings after the look, about the eye or the shoulder: front and rear sight come onto the line together.
        Vector3 wanted = Vector3.Transform(sightWay, rotation);
        if (!v.SwingInitialized) (v.Swing, v.SwingInitialized) = (new SecondOrderDynamics(sockets.SwingSpeed, sockets.SwingDamping, sockets.SwingResponse, wanted), true);
        if (FabrikSolver.TryNormalize(v.Swing.Update(dt, wanted), out var swung) && Vector3.Dot(swung, wanted) > 0f)
        {
            var behind = FabrikSolver.FromToRotation(wanted, swung);
            Vector3 about = Vector3.Lerp(shoulder, eye, t);
            grip = about + Vector3.Transform(grip - about, behind);
            rotation = Quaternion.Normalize(Quaternion.Concatenate(rotation, behind));
        }
        else v.Swing.Reset(wanted);
        v.SocketAimed = true;
        v.AimShoulder = shoulderAt;
        v.AimEye = eyeAt;
        v.AimPoint = from + point.ToDouble();
        return true;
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

