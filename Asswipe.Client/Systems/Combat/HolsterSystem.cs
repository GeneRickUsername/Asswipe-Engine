using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Animation;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.IK;
using Asswipe.Shared.Components.Player;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Animation;
using Asswipe.Shared.Extensions;
using Asswipe.Shared.Prototypes.Combat;
using Asswipe.Systems.IK;
using Silk.NET.Maths;
using Asswipe.Client.Systems.Body;
using Asswipe.Client.Systems.Machines;

namespace Asswipe.Client.Systems.Combat;

/// <summary>
/// Belt holsters and guard zones, through the hands' IK (full grip-socket transforms, see FABRIKSolverSystem):
/// <list type="bullet">
/// <item><b>Holsters</b>: each carried weapon gets a <see cref="HolsterSlot"/> (its definition's preferred one, else the
/// first free slot that takes it; two-handed weapons only go in slots without <see cref="HolsterSlot.OneHandedOnly"/>).</item>
/// <item><b>Swapping</b>: over the swap the drawing hand reaches to the old weapon's slot (put away, 0 - 30%), travels to
/// the new weapon's slot (30 - 60%: the hand is empty), then brings the new weapon up (60 - 100%).
/// <see cref="HeldSlot"/> tells the view which weapon is in the hand at each moment.</item>
/// <item><b>Guarding</b>: while blocking with a melee weapon, the <see cref="BlockZone"/> nearest the aim becomes active and
/// the weapon hand moves to its guard pose, laying the weapon's block rails across it; a one-handed weapon with an
/// offhand shield also brings the shield up in front of the same zone.</item>
/// </list>
/// The hands are placed at the IkPriority stage of the pose evaluation, after every IkOverrides layer (gait, attacks,
/// clinch, pain clutch), in one fixed order: the firearm view (<see cref="FirearmViewSystem.PoseRig"/>), then holsters and
/// guard zones, then a chosen wound press (<see cref="Asswipe.Client.Systems.Body.NerveSystem.PlacePressHands"/>), which
/// takes back the arms it holds. <see cref="Update"/> only forgets dead rigs.
/// </summary>
public sealed class HolsterSystem : EntitySystem
{
    [Dependency] private FirearmViewSystem _firearm = default!;
    [Dependency] private BowViewSystem _bow = default!;
    [Dependency] private NerveSystem _nerve = default!;
    [Dependency] private MachineHandSystem _machineHand = default!;
    [Dependency] private PedalFootSystem _pedalFoot = default!;

    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => 22;

    /// <summary>Fractions of a swap: hand at the old holster, then at the new one.</summary>
    public const float PutAwayAt = 0.3f, DrawAt = 0.6f;
    /// <summary>Chest height the guard zones are chosen from (rig frame, m).</summary>
    public static readonly Vector3 GuardEye = new(0f, 1.35f, 0f);
    /// <summary>How much the aim's up/down counts when choosing a guard zone.</summary>
    public const float GuardPitchGain = 2.5f;
    /// <summary>How quickly the guard moves between zones (1/s).</summary>
    public float GuardSharpness = 22f;

    private readonly QueryDescription _query = new QueryDescription().WithAll<NaturalWeaponsComponent, CombatActionComponent, TransformComponent>();
    private readonly List<Entity> _entities = new();

    private sealed class State
    {
        public bool Swapping;
        public Vector3D<double> SwapStartPos;
        public Quaternion SwapStartRot = Quaternion.Identity;
        public bool GuardInit;
        public Vector3D<double> GuardPos, ShieldPos;
        public Quaternion GuardRot = Quaternion.Identity, ShieldRot = Quaternion.Identity;
        public readonly HashSet<string> Driven = new(StringComparer.Ordinal);
        public int HeldSlot = -1;
    }

    private readonly Dictionary<Entity, State> _states = new();
    private readonly HashSet<string> _drivenNow = new(StringComparer.Ordinal);

    /// <summary>Weapon index whose weapon is in the drawing hand right now (-1 = empty hand / unarmed).</summary>
    public int HeldSlot(Entity e)
    {
        if (_states.TryGetValue(e, out var s)) return s.HeldSlot;
        return e.Has<NaturalWeaponsComponent>() ? new WeaponView(e).Current : -1;
    }

    public override void Update(float deltaTime)
    {
        _entities.Clear();
        Core.World.Query(in _query, (Entity e) => _entities.Add(e));
        if (_states.Count > _entities.Count)
            foreach (var dead in _states.Keys.Where(k => !SkeletonHierarchy.IsAlive(k)).ToList()) _states.Remove(dead);
    }

    /// <summary>The hand layers in order: gun, holsters and guard zones, a machine panel, then a chosen wound press.</summary>
    [Event]
    public void OnPoseEvaluation(ref PoseEvaluationEvent ev)
    {
        if (ev.Stage != PoseEvaluationStage.IkPriority) return;
        Entity e = ev.RootEntity;
        if (!SkeletonHierarchy.IsAlive(e)) return;
        _firearm.PoseRig(e, ev.DeltaTime);
        _bow.PoseRig(e, ev.DeltaTime);
        if (e.Has<NaturalWeaponsComponent>() && e.Has<CombatActionComponent>() && e.Has<TransformComponent>())
        {
            if (!_states.TryGetValue(e, out var st)) _states[e] = st = new State();
            Drive(e, st, Math.Clamp(ev.DeltaTime, 0f, 0.05f));
        }
        _machineHand.PoseRig(e, ev.DeltaTime); // at a machine the active hand leaves its weapon pose for the panel
        _pedalFoot.PoseRig(e, ev.DeltaTime);
        _nerve.PlacePressHands(in ev);
    }

    private void Drive(Entity e, State st, float dt)
    {
        var weapons = new WeaponView(e);
        ref var a = ref e.Get<CombatActionComponent>();
        var frame = PoseAuthoring.GetRigFrame(e);
        _drivenNow.Clear();

        var slots = e.Has<HolsterComponent>() ? e.Get<HolsterComponent>().Slots : null;

        // ------------------------------------------------------------------ swapping: put away, then draw
        st.HeldSlot = weapons.Current;
        if (a.State == CombatActionState.Swapping && a.StateLength > 0f)
        {
            float t = Math.Clamp(a.StateTime / a.StateLength, 0f, 1f);
            if (!st.Swapping)
            {
                st.Swapping = true;
                if (!TryHandSocket(e, "hand.R", out st.SwapStartPos, out st.SwapStartRot))
                    (st.SwapStartPos, st.SwapStartRot) = (frame.ToWorld(new Vector3(-0.3f, 1.05f, 0.2f)), frame.Rotation);
            }
            st.HeldSlot = t < PutAwayAt ? weapons.Current : t < DrawAt ? -1 : a.SwapTarget;

            if (slots != null)
            {
                var start = (st.SwapStartPos, st.SwapStartRot);
                var targetItem = a.SwapToItem;
                var source = targetItem == Entity.Null ? null : slots.FirstOrDefault(s => s.Storage.Item == targetItem);
                var dest = Weapon(weapons, weapons.Current) is { } held ? WeaponGripSystem.Destination(slots, held, source) : null;
                var from = HolsterOf(e, frame, dest, weapons.IdAt(weapons.Current), out bool hasFrom);
                var to = HolsterOf(e, frame, source, targetItem != Entity.Null && targetItem.Has<WeaponItemComponent>() ? targetItem.Get<WeaponItemComponent>().Weapon : null, out bool hasTo);
                if (!hasFrom) from = start;
                if (!hasTo) to = from;
                (Vector3D<double> P, Quaternion R) target;
                if (t < PutAwayAt) target = Blend(start, from, Ease(t / PutAwayAt));
                else if (t < DrawAt) target = Blend(from, to, Ease((t - PutAwayAt) / (DrawAt - PutAwayAt)));
                else target = Blend(to, start, Ease((t - DrawAt) / (1f - DrawAt)));
                if (hasFrom || hasTo) SetHand(e, NaturalWeaponsComponent.HandBoneOf(e, "hand.R"), target.P, target.R);
            }
        }
        else st.Swapping = false;

        // ------------------------------------------------------------------ guard zones
        bool guarding = false;
        if (e.Has<BlockZonesComponent>())
        {
            ref var zones = ref e.Get<BlockZonesComponent>();
            var weapon = Weapon(weapons, weapons.Current);
            bool melee = weapon == null || !weapon.IsRanged;
            zones.Active = -1;
            if (a.Blocking && !a.Staggered && melee && zones.Zones is { Count: > 0 })
            {
                zones.Active = zones.Forced >= 0 && zones.Forced < zones.Zones.Count ? zones.Forced : PickZone(e, frame, zones.Zones);
                var zone = zones.Zones[zones.Active];
                var pos = frame.ToWorld(zone.GuardHand);
                Quaternion rot = Quaternion.Normalize(Quaternion.Concatenate(LookRotation(zone.GuardForward, zone.GuardUp), frame.Rotation));
                float k = 1f - MathF.Exp(-GuardSharpness * dt);
                if (!st.GuardInit) { st.GuardPos = pos; st.GuardRot = rot; }
                st.GuardPos = Vector3D.Lerp(st.GuardPos, pos, k);
                st.GuardRot = Quaternion.Slerp(st.GuardRot, rot, k);
                // Unarmed, a body whose holsters don't take the guard zones (the player) guards with the Atk_Guard key
                // instead (ManeuverAnimationSystem).
                bool fallback = weapon != null ? string.IsNullOrEmpty(a.GuardPoseId)
                    : weapons.Current < 0 && e.Has<HolsterComponent>() && e.Get<HolsterComponent>().UnarmedGuardZones;
                if (fallback && !st.Swapping && a.State is not (CombatActionState.Windup or CombatActionState.Active or CombatActionState.Recovery)
                    && a.Defense != AutoDefense.Intercept)
                    SetHand(e, NaturalWeaponsComponent.HandBoneOf(e, "hand.R"), st.GuardPos, st.GuardRot);

                // A one-handed weapon with a shield on the other arm: the shield covers the same zone, a hand's width
                // further out and to the shield side.
                var offId = NaturalWeaponsComponent.OffhandOf(e);
                var shield = offId.IsValid ? Proto.TryIndex<CombatWeaponPrototype>(offId.Id!) : null;
                if (shield != null && !(weapon?.TwoHanded ?? false))
                {
                    var sp = frame.ToWorld(zone.Center with { Z = zone.GuardHand.Z + 0.08f, X = zone.Center.X + 0.12f });
                    Quaternion sr = Quaternion.Normalize(Quaternion.Concatenate(LookRotation(Vector3.UnitZ, Vector3.UnitY), frame.Rotation));
                    if (!st.GuardInit) { st.ShieldPos = sp; st.ShieldRot = sr; }
                    st.ShieldPos = Vector3D.Lerp(st.ShieldPos, sp, k);
                    st.ShieldRot = Quaternion.Slerp(st.ShieldRot, sr, k);
                    SetHand(e, "hand.L", st.ShieldPos, st.ShieldRot);
                }
                st.GuardInit = true;
                guarding = true;
            }
        }
        if (!guarding) st.GuardInit = false;

        // Hands driven last frame but not now go back to the animation (position only).
        foreach (var bone in st.Driven)
            if (!_drivenNow.Contains(bone)) Release(e, bone);
        st.Driven.Clear();
        foreach (var bone in _drivenNow) st.Driven.Add(bone);
    }

    /// <summary>Zone whose centre, seen from the chest, lies nearest the aim (the body's forward without an aim).</summary>
    private static int PickZone(Entity e, PoseAuthoring.RigFrame frame, List<BlockZone> zones)
    {
        Vector3 aimWorld = e.Has<AimComponent>() && e.Get<AimComponent>().Initialized && e.Get<AimComponent>().Direction.LengthSquared() > 0.5f
            ? Vector3.Normalize(e.Get<AimComponent>().Direction)
            : Vector3.Transform(Vector3.UnitZ, frame.Rotation);
        Vector3 aim = Vector3.Transform(aimWorld, Quaternion.Inverse(frame.Rotation));
        // The aim's pitch is clamped well short of the feet, so its vertical part is exaggerated: looking about 20 deg
        // down already brings the guard to the low zone.
        aim.Y *= GuardPitchGain;
        aim = FabrikSolver.TryNormalize(aim, out var n) ? n : Vector3.UnitZ;
        int best = 0;
        float bestDot = float.MinValue;
        for (int i = 0; i < zones.Count; i++)
        {
            Vector3 d = zones[i].Center - GuardEye;
            if (!FabrikSolver.TryNormalize(d, out d)) continue;
            float dot = Vector3.Dot(d, aim);
            if (dot > bestDot) { bestDot = dot; best = i; }
        }
        return best;
    }

    private CombatWeaponPrototype? Weapon(in WeaponView weapons, int slot) =>
        slot >= 0 && slot < weapons.Count && weapons.IdAt(slot) is { } id ? Proto.TryIndex<CombatWeaponPrototype>(id) : null;

    private (Vector3D<double> P, Quaternion R) HolsterOf(Entity e, PoseAuthoring.RigFrame frame, HolsterSlot? slot, string? weapon, out bool ok)
    {
        ok = false;
        if (slot == null) return default;
        ok = TryHolsterWorld(e, frame, slot, out var p, out var r);
        // The hand goes where it will hold the weapon that is, or goes, there.
        if (ok && Proto.TryIndex<WeaponDefinitionPrototype>(weapon ?? string.Empty) is { } def && def.FindSocket(WeaponSocketKind.Grip) is { Hand.Length: > 0 } grip)
        {
            r = HandSockets.Stowed(def, r);
            HandSockets.ToEffector(e, NaturalWeaponsComponent.HandBoneOf(e, "hand.R"), grip.Hand, ref p, ref r);
        }
        return (p, r);
    }

    /// <summary>World transform of a holster socket (the stowed weapon's frame: its grip goes here).</summary>
    public static bool TryHolsterWorld(Entity e, PoseAuthoring.RigFrame frame, HolsterSlot slot, out Vector3D<double> position, out Quaternion rotation)
    {
        position = default;
        rotation = Quaternion.Identity;
        Vector3D<double> basePoint = frame.Origin;
        if (!string.IsNullOrWhiteSpace(slot.Bone))
        {
            if (!TryBone(e, slot.Bone, out var bone)) return false;
            basePoint = SkeletonHierarchy.ComputeWorldMatrix(bone).GetTranslation();
        }
        position = basePoint + Vector3.Transform(slot.Position, frame.Rotation).ToDouble();
        Quaternion local = slot.Rotation.LengthSquared() > 1e-8f ? Quaternion.Normalize(slot.Rotation) : Quaternion.Identity;
        rotation = Quaternion.Normalize(Quaternion.Concatenate(local, frame.Rotation));
        return true;
    }

    private static readonly Dictionary<Entity, Dictionary<string, Entity>> BoneMaps = new();

    /// <summary>
    /// Bone <paramref name="name"/> of <paramref name="rig"/>, through a per-rig name map. The map is rebuilt when it is
    /// empty: a lookup made before the rig's mesh has loaded (the first frames after a spawn) must not cache "no bones"
    /// for good, or everything placed on bones (holstered weapons, worn armor, kits) stays hidden on that character.
    /// </summary>
    public static bool TryBone(Entity rig, string name, out Entity bone)
    {
        if (!BoneMaps.TryGetValue(rig, out var map) || map.Count == 0 || (map.TryGetValue(name, out bone) && !SkeletonHierarchy.IsAlive(bone)))
        {
            if (BoneMaps.Count > 256) BoneMaps.Clear();
            map = new Dictionary<string, Entity>(StringComparer.Ordinal);
            SkeletonHierarchy.BuildBoneNameMap(rig, map);
            BoneMaps[rig] = map;
        }
        return map.TryGetValue(name, out bone) && SkeletonHierarchy.IsAlive(bone);
    }

    /// <summary>Hand chain specs (their effector sockets) of rigs whose own chains were cleared by an editor, by rig and hand bone.</summary>
    public static readonly Dictionary<(Entity Rig, string Hand), FabrikChainSpec> EditorSockets = new();

    /// <summary>World transform of a hand's grip socket (the chain's effector socket), from the current bones.</summary>
    public static bool TryHandSocket(Entity rig, string hand, out Vector3D<double> position, out Quaternion rotation)
    {
        position = default;
        rotation = Quaternion.Identity;
        if (!TryBone(rig, hand, out var bone)) return false;
        FabrikChainSpec spec = default;
        bool found = false;
        if (rig.Has<FabrikChainSourceComponent>() && rig.Get<FabrikChainSourceComponent>().Chains is { } chains)
            foreach (var c in chains)
                if (c.EndEffectorBone == hand) { spec = c; found = true; break; }
        // A rig staged without its IK chains (the pose editors) keeps the grip sockets here.
        if (!found && EditorSockets.TryGetValue((rig, hand), out var staged)) { spec = staged; found = true; }
        Quaternion handRot = FABRIKSolverSystem.ComputeWorldRotation(bone);
        var handPos = SkeletonHierarchy.ComputeWorldMatrix(bone).GetTranslation();
        if (found && spec.HasEffectorSocket)
        {
            position = handPos + Vector3.Transform(spec.EffectorSocketPosition, handRot).ToDouble();
            rotation = Quaternion.Normalize(Quaternion.Concatenate(Quaternion.Normalize(spec.EffectorSocketRotation), handRot));
        }
        else
        {
            position = handPos;
            rotation = handRot;
        }
        return double.IsFinite(position.X + position.Y + position.Z);
    }

    private void SetHand(Entity e, string bone, in Vector3D<double> position, Quaternion rotation)
    {
        if (!e.Has<FabrikChainSourceComponent>()) return;
        var chains = e.Get<FabrikChainSourceComponent>().Chains;
        if (chains == null) return;
        for (int i = 0; i < chains.Count; i++)
        {
            if (!string.Equals(chains[i].EndEffectorBone, bone, StringComparison.Ordinal)) continue;
            var spec = chains[i];
            spec.TargetPosition = position; spec.Claimed = true;
            bool socket = spec.HasEffectorSocket;
            spec.TargetRotation = rotation;
            spec.HasTargetRotation = socket;
            spec.TargetIsSocket = socket;
            chains[i] = spec;
            _drivenNow.Add(bone);
        }
    }

    private static void Release(Entity e, string bone)
    {
        if (!e.Has<FabrikChainSourceComponent>()) return;
        var chains = e.Get<FabrikChainSourceComponent>().Chains;
        if (chains == null) return;
        for (int i = 0; i < chains.Count; i++)
        {
            if (!string.Equals(chains[i].EndEffectorBone, bone, StringComparison.Ordinal)) continue;
            var spec = chains[i];
            if (spec.Claimed) continue;
            spec.HasTargetRotation = false;
            spec.TargetIsSocket = false;
            chains[i] = spec;
        }
    }

    private static (Vector3D<double>, Quaternion) Blend((Vector3D<double> P, Quaternion R) a, (Vector3D<double> P, Quaternion R) b, float t) =>
        (Vector3D.Lerp(a.P, b.P, (double)t), Quaternion.Slerp(a.R, b.R, t));

    private static float Ease(float t)
    {
        t = Math.Clamp(t, 0f, 1f);
        return t * t * (3f - 2f * t);
    }

    /// <summary>Rotation taking +Z to <paramref name="forward"/> and +Y toward <paramref name="up"/>.</summary>
    public static Quaternion LookRotation(Vector3 forward, Vector3 up)
    {
        if (!FabrikSolver.TryNormalize(forward, out var z)) z = Vector3.UnitZ;
        if (!FabrikSolver.TryNormalize(Vector3.Cross(up, z), out var x)) x = FabrikSolver.AnyPerpendicular(z);
        Vector3 y = Vector3.Cross(z, x);
        var m = new Matrix4x4(x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, z.X, z.Y, z.Z, 0, 0, 0, 0, 1);
        return Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(m));
    }
}
