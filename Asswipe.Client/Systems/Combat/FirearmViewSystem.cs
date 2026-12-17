using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.Maps;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Animation;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Extensions;
using Silk.NET.Maths;
using Asswipe.Shared.Components.IK;
using Asswipe.Shared.Components.Mesh;
using Asswipe.Shared.Components.Player;
using Asswipe.Shared.Components.Weapons;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Movement;
using Asswipe.Shared.Prototypes.Combat;
using Asswipe.Shared.Weapons;

namespace Asswipe.Client.Systems.Combat;

/// <summary>Client-only presentation state of a drawn firearm (spring states, the part entities, IK bookkeeping).</summary>
public struct FirearmViewComponent : IComponent
{
    public Entity Frame;
    public Entity Slide;
    public Entity Magazine;
    public SecondOrderDynamics GripFollow;
    public bool FollowInitialized;
    /// <summary>Recoil spring: positional kick (weapon space: x right, y up, z forward) and muzzle rise (radians).</summary>
    public Vector3 KickOffset;
    public Vector3 KickVelocity;
    public float Rise;
    public float RiseVelocity;
    public int SeenShots;
    public bool ShotsSeeded;
    public bool HandsOverridden;
    /// <summary>World pose of the grip this frame (tests, muzzle effects).</summary>
    public Vector3 GripPosition;
    public Quaternion GripRotation;
    public Vector3 SupportHand;
    public float SlideBack;
    /// <summary>World pose of the Muzzle socket (Weapon Editor definitions), else the slide's front.</summary>
    public Vector3 MuzzlePosition;
    public Quaternion MuzzleRotation;
    /// <summary>The weapon was placed from the character's <see cref="AimSocketsComponent"/> this frame.</summary>
    public bool SocketAimed;
    /// <summary>World shoulder and eye sockets and the aim point the weapon converged on (tests, debug).</summary>
    public Vector3 AimShoulder, AimEye, AimPoint;
    /// <summary>Parts built from a <see cref="WeaponDefinitionPrototype"/> (replace Frame/Slide/Magazine when present).</summary>
    public List<Entity>? DefinedParts;
    public string? DefinitionId;
}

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

    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => 20;

    public float ShoulderHeight = 1.42f;
    public float ShoulderSide = 0.17f;
    public float RecoilStiffness = 260f;
    public float RecoilDamping = 22f;
    public Vector3 RecoilKick = new(0f, 0.25f, -1.6f);
    public float RiseKick = 9f;

    private static readonly QueryDescription Guns = new QueryDescription().WithAll<FirearmComponent, TransformComponent>();
    private readonly List<Entity> _scratch = new();
    private static readonly Vector4 FrameColor = new(0.12f, 0.12f, 0.13f, 1f);
    private static readonly Vector4 SlideColor = new(0.22f, 0.22f, 0.24f, 1f);
    private static readonly Vector4 MagColor = new(0.3f, 0.27f, 0.2f, 1f);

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
            v.FollowInitialized = false;
            return;
        }

        var t = e.Get<TransformComponent>();
        Vector3 body = t.Position.ToFloat();
        Vector3 up = Vector3.Transform(Vector3.UnitY, t.Rotation);
        Vector3 bodyFwd = Vector3.Transform(Vector3.UnitZ, t.Rotation);
        var aim = e.Has<AimComponent>() ? e.Get<AimComponent>() : default;
        Vector3 dir = aim.Initialized && aim.Direction.LengthSquared() > 0.5f ? Vector3.Normalize(aim.Direction) : bodyFwd;
        Vector3 right = Vector3.Cross(dir, up);
        right = right.LengthSquared() > 1e-6f ? Vector3.Normalize(right) : Vector3.Normalize(Vector3.Cross(bodyFwd, up));
        Vector3 gunUp = Vector3.Normalize(Vector3.Cross(right, dir));
        float ads = aim.Zoom;

        // ------------------------------------------------------------------ recoil spring
        if (v.ShotsSeeded && f.ShotsFired > v.SeenShots)
        {
            float scale = aim.Aiming ? 0.6f : 1f;
            v.KickVelocity += RecoilKick * scale;
            v.RiseVelocity += RiseKick * scale;
        }
        v.SeenShots = f.ShotsFired;
        v.ShotsSeeded = true;
        v.KickVelocity += (-RecoilStiffness * v.KickOffset - RecoilDamping * v.KickVelocity) * dt;
        v.KickOffset += v.KickVelocity * dt;
        v.RiseVelocity += (-RecoilStiffness * v.Rise - RecoilDamping * v.RiseVelocity) * dt;
        v.Rise += v.RiseVelocity * dt;

        // ------------------------------------------------------------------ base pose (low ready -> sights)
        Vector3 grip;
        Quaternion look0;
        if (TryAimFromSockets(e, def, aim, dir, up, right, gunUp, ads, ref v, out grip, out look0))
        {
            // Socket aim decides the weapon's frame: the handling steps below work in it.
            dir = Vector3.Transform(Vector3.UnitZ, look0);
            gunUp = Vector3.Transform(Vector3.UnitY, look0);
            right = Vector3.Normalize(Vector3.Cross(dir, gunUp));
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
        float magDrop = 0f, hammer = f.HammerCocked ? 1f : 0f;
        if (def != null)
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
        if (!v.FollowInitialized) { v.GripFollow = new SecondOrderDynamics(4.5f, 0.55f, 1.2f, grip); v.FollowInitialized = true; }
        Vector3 followed = v.GripFollow.Update(dt, grip);
        followed += right * v.KickOffset.X + gunUp * v.KickOffset.Y + dir * v.KickOffset.Z;

        Quaternion look = look0;
        Quaternion rot = Quaternion.Normalize(Quaternion.Concatenate(
            Quaternion.Concatenate(Quaternion.CreateFromAxisAngle(Vector3.UnitZ, cant), Quaternion.CreateFromAxisAngle(Vector3.UnitX, -v.Rise * 0.08f)), look));
        support += followed - grip;
        v.GripPosition = followed;
        v.GripRotation = rot;
        v.SupportHand = support;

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
                PlacePart(v.DefinedParts[i], followed + Vector3.Transform(local, rot), Quaternion.Normalize(Quaternion.Concatenate(part.Rotation, rot)), part.Size, visible);
            }
            var muzzle = def.FindSocket(WeaponSocketKind.Muzzle);
            v.MuzzlePosition = followed + Vector3.Transform((muzzle?.Position ?? new Vector3(0, 0.06f, 0.165f)) - gripLocal, rot);
            v.MuzzleRotation = Quaternion.Normalize(Quaternion.Concatenate(muzzle?.Rotation ?? Quaternion.Identity, rot));
        }
        else
        {
            PlacePart(v.Frame, followed + upR * 0.02f + fwdR * 0.06f, rot, new Vector3(0.032f, 0.05f, 0.17f), true);
            PlacePart(v.Slide, followed + upR * 0.06f + fwdR * (0.07f - slideBack), rot, new Vector3(0.03f, 0.032f, 0.19f), true);
            PlacePart(v.Magazine, followed - upR * 0.04f + fwdR * 0.005f, rot, new Vector3(0.024f, 0.11f, 0.035f), f.MagazineInserted);
            v.MuzzlePosition = followed + upR * 0.06f + fwdR * 0.165f;
            v.MuzzleRotation = rot;
        }

        // ------------------------------------------------------------------ hands
        var gripSocket = def?.FindSocket(WeaponSocketKind.Grip);
        SetHand(e, def?.HandBone ?? "hand.R", followed, gripSocket == null ? rot : Quaternion.Normalize(Quaternion.Concatenate(gripSocket.Rotation, rot)));
        SetHand(e, def?.SupportBone ?? "hand.L", support, SupportRotation(def, rot));
        v.HandsOverridden = true;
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

    private static void PlacePart(Entity part, Vector3 position, Quaternion rotation, Vector3 size, bool visible)
    {
        if (!SkeletonHierarchy.IsAlive(part)) return;
        ref var t = ref part.Get<TransformComponent>();
        t.Position = position.ToDouble();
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

    private static void SetHand(Entity e, string bone, Vector3 position, Quaternion rotation)
    {
        if (!e.Has<FabrikChainSourceComponent>()) return;
        var chains = e.Get<FabrikChainSourceComponent>().Chains;
        if (chains == null) return;
        for (int i = 0; i < chains.Count; i++)
        {
            if (!string.Equals(chains[i].EndEffectorBone, bone, StringComparison.Ordinal)) continue;
            var spec = chains[i];
            spec.TargetPosition = position.ToDouble(); spec.Claimed = true;
            // Full transform when the rig gives the hand a grip socket (the socket's +Z/+Y line up with the gun's), so the
            // hand turns with the weapon; otherwise position only and the hand keeps its animated rotation.
            bool socket = spec.EffectorSocketRotation.LengthSquared() > 1e-8f;
            spec.TargetRotation = rotation;
            spec.HasTargetRotation = socket;
            spec.TargetIsSocket = socket;
            chains[i] = spec;
        }
    }

    private static void ReleaseHands(Entity e)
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

    /// <summary>
    /// Places the weapon from the character's aim sockets: hip fire holds the grip at <see cref="AimSocketsComponent.HipGrip"/>
    /// from the shoulder socket and turns the weapon so its Muzzle socket points at the aim point; aiming down sights puts
    /// the Sight socket on the eye socket's line to the aim point and turns the sight along that line. The two blend by
    /// <paramref name="ads"/>. False when the character has no aim sockets or the bones are missing.
    /// </summary>
    private static bool TryAimFromSockets(Entity e, WeaponDefinitionPrototype? def, in AimComponent aim, Vector3 dir, Vector3 up,
        Vector3 right, Vector3 gunUp, float ads, ref FirearmViewComponent v, out Vector3 grip, out Quaternion rotation)
    {
        grip = default;
        rotation = Quaternion.Identity;
        if (!e.Has<AimSocketsComponent>()) return false;
        var sockets = e.Get<AimSocketsComponent>();
        var frame = PoseAuthoring.GetRigFrame(e);
        if (!TrySocket(e, frame, sockets.Shoulder, out var shoulder) || !TrySocket(e, frame, sockets.Eye, out var eye)) return false;

        Vector3 point = aim.Initialized && FabrikSolver.IsFinite(aim.Target) ? aim.Target : eye + dir * 50f;
        float minConv = MathF.Max(0.5f, sockets.MinConvergence);
        if (Vector3.Dot(point - eye, dir) < minConv) point = eye + dir * minConv;

        Vector3 gripLocal = def?.FindSocket(WeaponSocketKind.Grip)?.Position ?? Vector3.Zero;
        var muzzle = def?.FindSocket(WeaponSocketKind.Muzzle);
        var sight = def?.FindSocket(WeaponSocketKind.Sight);
        Vector3 muzzleLocal = (muzzle?.Position ?? new Vector3(0f, 0.06f, 0.165f)) - gripLocal;
        Quaternion muzzleInv = Quaternion.Inverse(Unit(muzzle?.Rotation));
        Vector3 sightLocal = (sight?.Position ?? new Vector3(0f, 0.085f, -0.02f)) - gripLocal;
        Quaternion sightInv = Quaternion.Inverse(Unit(sight?.Rotation));

        // Hip fire: grip from the shoulder, muzzle converged on the aim point (two passes: turning moves the muzzle).
        Vector3 hipGrip = shoulder + right * sockets.HipGrip.X + gunUp * sockets.HipGrip.Y + dir * sockets.HipGrip.Z;
        Quaternion hipRot = LookRotation(dir, gunUp);
        for (int pass = 0; pass < 2; pass++)
        {
            Vector3 muzzleWorld = hipGrip + Vector3.Transform(muzzleLocal, hipRot);
            if (!FabrikSolver.TryNormalize(point - muzzleWorld, out var toPoint)) break;
            hipRot = Quaternion.Normalize(Quaternion.Concatenate(muzzleInv, LookRotation(toPoint, up)));
        }

        // Aiming down sights: the sight on the eye line.
        if (!FabrikSolver.TryNormalize(point - eye, out var sightLine)) sightLine = dir;
        Quaternion adsRot = Quaternion.Normalize(Quaternion.Concatenate(sightInv, LookRotation(sightLine, up)));
        Vector3 sightOffset = Vector3.Transform(sightLocal, adsRot);
        float sightDistance = sockets.SightDistance;
        // Bring the weapon back along the eye line when the firing arm can't reach that far out.
        if (TryArmReach(e, def?.HandBone ?? "hand.R", out float reach))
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
        v.SocketAimed = true;
        v.AimShoulder = shoulder;
        v.AimEye = eye;
        v.AimPoint = point;
        return true;
    }

    /// <summary>Shoulder to grip-socket length of an arm (upper arm + forearm + the hand's effector socket).</summary>
    private static bool TryArmReach(Entity rig, string hand, out float reach)
    {
        reach = 0f;
        if (!HolsterSystem.TryBone(rig, hand, out var h) || !SkeletonHierarchy.TryGetParent(h, out var fore) || !SkeletonHierarchy.TryGetParent(fore, out var upper))
            return false;
        Vector3 P(Entity b) => SkeletonHierarchy.ComputeWorldMatrix(b).GetTranslation().ToFloat();
        reach = Vector3.Distance(P(upper), P(fore)) + Vector3.Distance(P(fore), P(h));
        if (rig.Has<FabrikChainSourceComponent>() && rig.Get<FabrikChainSourceComponent>().Chains is { } chains) 
            foreach (var c in chains)
                if (c.EndEffectorBone == hand && c.HasEffectorSocket) { reach += c.EffectorSocketPosition.Length(); break; }
        return reach > 0.1f && float.IsFinite(reach);
    }

    private static Quaternion Unit(Quaternion? q) =>
        q is { } r && r.LengthSquared() > 1e-8f ? Quaternion.Normalize(r) : Quaternion.Identity;

    /// <summary>World position of a character socket (bone + rig-oriented offset).</summary>
    public static bool TrySocket(Entity rig, PoseAuthoring.RigFrame frame, CharacterSocket? socket, out Vector3 position)
    {
        position = default;
        if (socket == null) return false;
        Vector3D<double> basePoint = frame.Origin;
        if (!string.IsNullOrWhiteSpace(socket.Bone))
        {
            if (!HolsterSystem.TryBone(rig, socket.Bone, out var bone)) return false;
            basePoint = SkeletonHierarchy.ComputeWorldMatrix(bone).GetTranslation();
        }
        position = (basePoint + Vector3.Transform(socket.Offset, frame.Rotation).ToDouble()).ToFloat();
        return FabrikSolver.IsFinite(position);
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
