using Asswipe.Shared.Events.Body;
using Asswipe.Shared.Systems.Space;
using System.Numerics;
using Asswipe.Shared.Data.Wormholes;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.Body;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Systems.Body;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Physics;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Combat;
using Asswipe.Shared.Physics;
using Asswipe.Shared.Prototypes.Body;
using Asswipe.Shared.Prototypes.Combat;
using Asswipe.Shared.Prototypes.Physics;
using Asswipe.Shared.Weapons;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Combat;

/// <summary>
/// The shared damage pipeline for players and enemies.
///
/// <para>Hit detection ray/sweep-tests every character's bone colliders (their <see cref="RagdollProfilePrototype"/>) with
/// <see cref="BoneColliderMath"/>, so animated characters need no physics bodies to be hit. Each hit finds the
/// <see cref="ArmorComponent"/> plates covering that point, resolves them in <see cref="DamageModel"/> (projectiles through
/// <see cref="BallisticPenetrationCalculatorSystem.ComputePenetrationMmSq"/>), wears the plates, then raises
/// <see cref="CharacterHitEvent"/> (the hit reaction: flinch, partial, knockdown or limp, see HitReactionSystem) and
/// <see cref="DamageDealtEvent"/>, from which the body (organs, blood, pain) takes the damage. There are no hit points: a
/// hit is lethal when it destroys the brain (<see cref="BodySystem"/>); wounds kill later through blood loss or a stopped
/// heart.</para>
///
/// <para>Bullets that go fully through armor and still have speed over-penetrate: they leave the body at reduced speed and
/// can hit the next character along the line.</para>
/// </summary>
public sealed class DamageSystem : EntitySystem
{
    [Dependency] private WeaponPlacementSystem _heldWeapons = default!;

    /// <summary>How the last defended hit was stopped (rail name, inside the zone): tests and debug readouts.</summary>
    public DefenseDetail LastDefense { get; private set; }

    [Dependency] private BallisticPenetrationCalculatorSystem _ballistics = default!;
    [Dependency] private ShipSystem _ships = default!;
    [Dependency] private SpaceSystem _spaces = default!;
    [Dependency] private BodySystem _body = default!;
    [Dependency] private BodyLayerSystem _layers = default!;
    [Dependency] private EnergyShieldSystem _shields = default!;

    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -56;

    /// <summary>Bullets with less residual speed than this stop in a body without layers.</summary>
    public float OverPenetrationSpeed = 150f;
    /// <summary>Speed kept after passing through a body without layers.</summary>
    public float BodyExitSpeedFactor = 0.45f;
    public int MaxTargetsPerShot = 8;

    private readonly QueryDescription _targets = new QueryDescription().WithAll<RagdollComponent, TransformComponent>();
    private readonly List<ArmorStackEntry> _stack = new();
    private readonly List<ArmorPanelHit> _panels = new();
    /// <summary>Where each <see cref="_stack"/> entry came from: a worn piece's panel, or a profile plate (Piece = Null).</summary>
    private readonly List<(Entity Piece, int Index)> _sources = new();
    [Dependency] private ArmorPieceSystem _pieces = default!;

    /// <summary>How far in front of a body hit (m) worn armor pieces are looked for along the shot.</summary>
    public float PieceSearchDistance = 1.2f;
    /// <summary>
    /// How far past the body hit (m) panels still count: hit colliders are simplified shapes, and a panel that sits
    /// a little inside one (a helmet over a sphere head) is still in front of the flesh. Kept below a torso's depth so the
    /// far side's plates never count.
    /// </summary>
    public float PieceInsideDepth = 0.1f;
    private readonly List<Entity> _candidates = new();

    private const double TargetGridCell = 4.0;
    private readonly record struct CachedTarget(Entity Rig, RagdollProfilePrototype Profile, Dictionary<string, Entity> Bones, Vector3D<double> RootPos, int Slot);
    private readonly List<CachedTarget> _gridTargets = new();
    private readonly Dictionary<(long, long, long), List<int>> _targetGrid = new();
    private readonly List<List<int>> _targetBuckets = new();
    private readonly Stack<List<int>> _targetBucketPool = new();
    private readonly HashSet<int> _visitedTargets = new();
    private bool _targetGridActive;
    private uint _targetGridFrame = uint.MaxValue;

    private static (long, long, long) TargetCell(in Vector3D<double> p) =>
        ((long)Math.Floor(p.X / TargetGridCell), (long)Math.Floor(p.Y / TargetGridCell), (long)Math.Floor(p.Z / TargetGridCell));

    private void RebuildTargetGrid()
    {
        _gridTargets.Clear();
        for (int i = 0; i < _targetBuckets.Count; i++) { _targetBuckets[i].Clear(); _targetBucketPool.Push(_targetBuckets[i]); }
        _targetBuckets.Clear();
        _targetGrid.Clear();
        Core.World.Query(in _targets, (Entity rig) =>
        {
            var profile = ProfileOf(rig);
            if (profile == null || profile.Bodies.Count == 0) return;
            var bones = BoneMap(rig);
            if (!bones.TryGetValue(profile.Bodies[0].Bone, out var rootBone) || !SkeletonHierarchy.IsAlive(rootBone)) return;
            var rootPos = rootBone.Get<TransformComponent>().WorldMatrix.GetTranslation();
            int slot = _spaces.SlotAt(rootPos);
            int idx = _gridTargets.Count;
            _gridTargets.Add(new CachedTarget(rig, profile, bones, rootPos, slot));
            var cell = TargetCell(rootPos);
            if (!_targetGrid.TryGetValue(cell, out var bucket))
            {
                bucket = _targetBucketPool.Count > 0 ? _targetBucketPool.Pop() : new List<int>(6);
                _targetGrid[cell] = bucket;
                _targetBuckets.Add(bucket);
            }
            bucket.Add(idx);
        });
        _targetGridFrame = Timing.CurFrame;
    }

    /// <summary>Builds a 4 m spatial grid of character rigs once per frame so melee sweeps, bullets, and aim raycasts avoid O(N²) world/proto scans.</summary>
    public void BeginCombatFrame()
    {
        if (_targetGridFrame != Timing.CurFrame) RebuildTargetGrid();
        _targetGridActive = true;
    }

    public void EndCombatFrame()
    {
        // Keep cached target list valid for the rest of the same frame (used by CharacterRigSystem / CameraFocusSystem aim rays).
        _targetGridActive = false;
    }

    /// <summary>Last hits (debug overlay, console, tests).</summary>
    public readonly List<AppliedHit> RecentHits = new();

    public override void RegisterSystem() { }

    private int _frame;

    public override void Update(float deltaTime)
    {
        // Drop bone tracks of despawned rigs.
        if (_boneTracks.Count > 0 && ++_frame % 120 == 0)
            foreach (var dead in _boneTracks.Keys.Where(e => !SkeletonHierarchy.IsAlive(e)).ToList()) _boneTracks.Remove(dead);
        TrackBones(deltaTime);
    }

    // =========================================================================================================
    // Bone velocities
    // =========================================================================================================

    /// <summary>Each rig's collider centres last frame and their velocity (m/s), in profile body order.</summary>
    private sealed class BoneTrack
    {
        public Vector3D<double>[] Position = Array.Empty<Vector3D<double>>();
        public Vector3[] Velocity = Array.Empty<Vector3>();
        public bool Primed;
    }

    private readonly Dictionary<Entity, BoneTrack> _boneTracks = new();
    private readonly List<Entity> _trackRigs = new();

    /// <summary>
    /// Samples every character's collider centres once a frame, so a hit can tell how fast the struck limb was moving
    /// (<see cref="BoneVelocity"/>): a fist meeting a head that ducks into it lands harder than one catching it moving away.
    /// </summary>
    private void TrackBones(float dt)
    {
        if (!(dt > 1e-5f)) return;
        _trackRigs.Clear();
        Core.World.Query(in _targets, (Entity e) => _trackRigs.Add(e));
        bool crowd = _trackRigs.Count > 16;
        foreach (var rig in _trackRigs)
        {
            if (crowd && !ShouldTrackBones(rig)) continue;
            var profile = ProfileOf(rig);
            if (profile == null || profile.Bodies.Count == 0) continue;
            if (!_boneTracks.TryGetValue(rig, out var track)) _boneTracks[rig] = track = new BoneTrack();
            int n = profile.Bodies.Count;
            if (track.Position.Length != n)
            {
                track.Position = new Vector3D<double>[n];
                track.Velocity = new Vector3[n];
                track.Primed = false;
            }
            var bones = BoneMap(rig);
            for (int i = 0; i < n; i++)
            {
                var def = profile.Bodies[i];
                if (!bones.TryGetValue(def.Bone, out var bone) || !SkeletonHierarchy.IsAlive(bone)) continue;
                var p = BoneColliderMath.GetWorldPose(bone.Get<TransformComponent>().WorldMatrix, def).Center;
                if (track.Primed)
                {
                    var v = ((p - track.Position[i]) / dt).ToFloat();
                    // A teleport (respawn, a snap) is not a velocity.
                    track.Velocity[i] = v.LengthSquared() < 50f * 50f ? v : Vector3.Zero;
                }
                track.Position[i] = p;
            }
            track.Primed = true;
        }
    }

    private static bool ShouldTrackBones(Entity rig)
    {
        if (!rig.Has<Asswipe.Shared.Components.AI.AiComponent>() && rig.Has<Asswipe.Shared.Components.Movement.CombatMovementComponent>() && rig.Get<Asswipe.Shared.Components.Movement.CombatMovementComponent>().PlayerControlled)
            return true;
        if (rig.Has<TransformComponent>() && (rig.Get<TransformComponent>().Position - Asswipe.Client.Context.RenderFrameContext.Eye).LengthSquared > 25.0 * 25.0)
            return false;
        if (rig.Has<CombatActionComponent>())
        {
            ref readonly var a = ref rig.Get<CombatActionComponent>();
            if (a.State is CombatActionState.Windup or CombatActionState.Active || a.Blocking || a.Defense != AutoDefense.None) return true;
        }
        return false;
    }

    /// <summary>World velocity (m/s) of the collider on <paramref name="bone"/> over the last frame; zero when unknown.</summary>
    public Vector3 BoneVelocity(Entity rig, string bone)
    {
        var profile = ProfileOf(rig);
        if (profile == null || !_boneTracks.TryGetValue(rig, out var track)) return Vector3.Zero;
        for (int i = 0; i < profile.Bodies.Count && i < track.Velocity.Length; i++)
            if (profile.Bodies[i].Bone == bone) return track.Velocity[i];
        return Vector3.Zero;
    }

    // =========================================================================================================
    // Queries
    // =========================================================================================================

    public Dictionary<string, Entity> BoneMap(Entity rig) => SkeletonHierarchy.BoneMap(rig);

    public RagdollProfilePrototype? ProfileOf(Entity rig) =>
        rig.Has<RagdollComponent>() && rig.Get<RagdollComponent>().Profile.IsValid
            ? Proto.TryIndex<RagdollProfilePrototype>(rig.Get<RagdollComponent>().Profile.Id!) : null;

    /// <summary>World pose of the collider on <paramref name="bone"/> (aim point for AI, console and tests).</summary>
    public bool TryGetColliderPose(Entity rig, string bone, out ColliderPose pose, out BoneColliderDefinition? collider)
    {
        pose = default;
        collider = ProfileOf(rig)?.Find(bone);
        if (collider == null || !BoneMap(rig).TryGetValue(bone, out var b) || !SkeletonHierarchy.IsAlive(b)) return false;
        pose = BoneColliderMath.GetWorldPose(b.Get<TransformComponent>().WorldMatrix, collider);
        return true;
    }

    /// <summary>Ray (or sphere sweep) against every character's bone colliders. Nearest hit wins. An arm that is gone is only hit when
    /// <paramref name="boneFilter"/> asks for it.</summary>
    public bool Raycast(Vector3D<double> origin, Vector3 direction, float maxDistance, out CharacterRayHit hit, Entity ignore = default, float sweepRadius = 0f,
        Func<string, bool>? boneFilter = null)
    {
        return Trace(origin, direction, maxDistance, out hit, out _, ignore, sweepRadius, boneFilter, false, null);
    }

    public bool TraceShot(Vector3D<double> start, Vector3 direction, float length, out CharacterRayHit hit,
        out Vector3 hitDirection, Entity ignore, HashSet<Entity>? ignored = null) =>
        Trace(start, direction, length, out hit, out hitDirection, ignore, 0f, null, true, ignored, null);

    /// <summary>Traces a shot while ignoring specific already-penetrated (Target, Bone) pairs so bullets can re-enter another limb/torso on the same character.</summary>
    public bool TraceShot(Vector3D<double> start, Vector3 direction, float length, out CharacterRayHit hit,
        out Vector3 hitDirection, Entity ignore, HashSet<(Entity Target, string Bone)>? ignoredBones) =>
        Trace(start, direction, length, out hit, out hitDirection, ignore, 0f, null, true, null, ignoredBones);

    private bool Trace(Vector3D<double> start, Vector3 direction, float maxDistance, out CharacterRayHit hit,
        out Vector3 hitDirection, Entity ignore, float sweepRadius, Func<string, bool>? boneFilter, bool linked,
        HashSet<Entity>? ignored, HashSet<(Entity Target, string Bone)>? ignoredBones = null)
    {
        hit = default;
        hitDirection = direction = direction.LengthSquared() > 1e-10f ? Vector3.Normalize(direction) : Vector3.UnitZ;
        int here = linked ? _spaces.SlotAt(start) : 0;
        float best = maxDistance;
        bool found = false;

        // Lazily populate the per-frame cached target table (used by bullets, aim rays, and melee sweeps alike).
        if (_targetGridFrame != Timing.CurFrame) RebuildTargetGrid();

        // Use the 4 m spatial grid for melee sweeps AND same-space ballistic steps (up to 60 m) when cell volume is bounded!
        if (_gridTargets.Count > 0 && (!linked || !_spaces.Map.Several) && maxDistance <= 60f)
        {
            var end = start + (direction * maxDistance).ToDouble();
            double pad = 2.6 + sweepRadius;
            long minX = (long)Math.Floor((Math.Min(start.X, end.X) - pad) / TargetGridCell);
            long maxX = (long)Math.Floor((Math.Max(start.X, end.X) + pad) / TargetGridCell);
            long minY = (long)Math.Floor((Math.Min(start.Y, end.Y) - pad) / TargetGridCell);
            long maxY = (long)Math.Floor((Math.Max(start.Y, end.Y) + pad) / TargetGridCell);
            long minZ = (long)Math.Floor((Math.Min(start.Z, end.Z) - pad) / TargetGridCell);
            long maxZ = (long)Math.Floor((Math.Max(start.Z, end.Z) + pad) / TargetGridCell);
            long cellVol = (maxX - minX + 1) * (maxY - minY + 1) * (maxZ - minZ + 1);
            if (cellVol <= 256)
            {
                float radBoundSq = (2.5f + sweepRadius) * (2.5f + sweepRadius);
                _visitedTargets.Clear();
                for (long cx = minX; cx <= maxX; cx++)
                for (long cy = minY; cy <= maxY; cy++)
                for (long cz = minZ; cz <= maxZ; cz++)
                {
                    if (!_targetGrid.TryGetValue((cx, cy, cz), out var bucket)) continue;
                    for (int bi = 0; bi < bucket.Count; bi++)
                    {
                        int idx = bucket[bi];
                        if (!_visitedTargets.Add(idx)) continue;
                        var ct = _gridTargets[idx];
                        if (ct.Rig == ignore || ignored?.Contains(ct.Rig) == true || !SkeletonHierarchy.IsAlive(ct.Rig)) continue;
                        Vector3 toRoot = (ct.RootPos - start).ToFloat();
                        float along = Vector3.Dot(toRoot, direction);
                        if (along < -2.5f || along > best + 2.5f || (toRoot - direction * along).LengthSquared() > radBoundSq) continue;
                        foreach (var def in ct.Profile.Bodies)
                        {
                            if (ignoredBones != null && ignoredBones.Contains((ct.Rig, def.Bone))) continue;
                            if (boneFilter != null ? !boneFilter(def.Bone) : LimbSystem.Gone(ct.Rig, def.Bone)) continue;
                            if (!ct.Bones.TryGetValue(def.Bone, out var bone) || !SkeletonHierarchy.IsAlive(bone)) continue;
                            var pose = BoneColliderMath.GetWorldPose(bone.Get<TransformComponent>().WorldMatrix, def);
                            if (!BoneColliderMath.Raycast(def, pose, start, direction, best, out var h, sweepRadius) || h.Distance >= best) continue;
                            hitDirection = direction;
                            best = h.Distance;
                            hit = new CharacterRayHit(ct.Rig, def.Bone, def, h.Point, h.Normal, h.Distance);
                            found = true;
                        }
                    }
                }
                return found;
            }
        }

        // Same-frame cached target table fast path for bullets (linked) and long aim/camera rays: avoids 300x World.Query + Proto.TryIndex + BoneMap per ray!
        if (_gridTargets.Count > 0)
        {
            float radBoundSq = (2.5f + sweepRadius) * (2.5f + sweepRadius);
            for (int ti = 0; ti < _gridTargets.Count; ti++)
            {
                var ct = _gridTargets[ti];
                if (ct.Rig == ignore || ignored?.Contains(ct.Rig) == true || !SkeletonHierarchy.IsAlive(ct.Rig)) continue;
                var origin = start;
                var dir = direction;
                if (linked && ct.Slot != here)
                {
                    if (!_ships.Between(here, ct.Slot, out var poseToTarget)) continue;
                    origin = poseToTarget.Of(start);
                    dir = Vector3.Transform(direction, poseToTarget.TurnFloat);
                }
                Vector3 toRoot = (ct.RootPos - origin).ToFloat();
                float along = Vector3.Dot(toRoot, dir);
                if (along < -2.5f || along > best + 2.5f || (toRoot - dir * along).LengthSquared() > radBoundSq) continue;
                foreach (var def in ct.Profile.Bodies)
                {
                    if (ignoredBones != null && ignoredBones.Contains((ct.Rig, def.Bone))) continue;
                    if (boneFilter != null ? !boneFilter(def.Bone) : LimbSystem.Gone(ct.Rig, def.Bone)) continue;
                    if (!ct.Bones.TryGetValue(def.Bone, out var bone) || !SkeletonHierarchy.IsAlive(bone)) continue;
                    var pose = BoneColliderMath.GetWorldPose(bone.Get<TransformComponent>().WorldMatrix, def);
                    if (!BoneColliderMath.Raycast(def, pose, origin, dir, best, out var h, sweepRadius) || h.Distance >= best) continue;
                    hitDirection = dir;
                    best = h.Distance;
                    hit = new CharacterRayHit(ct.Rig, def.Bone, def, h.Point, h.Normal, h.Distance);
                    found = true;
                }
            }
            return found;
        }
        return false;

        _candidates.Clear();
        Core.World.Query(in _targets, (Entity e) => { if (e != ignore && ignored?.Contains(e) != true) _candidates.Add(e); });

        foreach (var rig in _candidates)
        {
            var profile = ProfileOf(rig);
            if (profile == null || profile.Bodies.Count == 0) continue;

            var bones = BoneMap(rig);
            if (!bones.TryGetValue(profile.Bodies[0].Bone, out var rootBone)) continue;
            var origin = start;
            var dir = direction;
            if (linked)
            {
                int there = _spaces.SlotAt(rootBone.Get<TransformComponent>().WorldMatrix.GetTranslation());
                if (here != there)
                {
                    if (!_ships.Between(here, there, out var poseToTarget)) continue;
                    origin = poseToTarget.Of(start);
                    dir = Vector3.Transform(direction, poseToTarget.TurnFloat);
                }
            }
            Vector3 toRoot = (rootBone.Get<TransformComponent>().WorldMatrix.GetTranslation() - origin).ToFloat();
            float along = Vector3.Dot(toRoot, dir);
            if (along < -2.5f || along > best + 2.5f || (toRoot - dir * along).LengthSquared() > (2.5f + sweepRadius) * (2.5f + sweepRadius)) continue;

            foreach (var def in profile.Bodies)
            {
                if (ignoredBones != null && ignoredBones.Contains((rig, def.Bone))) continue;
                if (boneFilter != null ? !boneFilter(def.Bone) : LimbSystem.Gone(rig, def.Bone)) continue;
                if (!bones.TryGetValue(def.Bone, out var bone) || !SkeletonHierarchy.IsAlive(bone)) continue;
                var pose = BoneColliderMath.GetWorldPose(bone.Get<TransformComponent>().WorldMatrix, def);
                if (!BoneColliderMath.Raycast(def, pose, origin, dir, best, out var h, sweepRadius) || h.Distance >= best) continue;
                hitDirection = dir;
                best = h.Distance;
                hit = new CharacterRayHit(rig, def.Bone, def, h.Point, h.Normal, h.Distance);
                found = true;
            }
        }
        return found;
    }

    /// <summary>
    /// Everything a shot along <paramref name="direction"/> crosses before reaching the body at <paramref name="hit"/>,
    /// outermost first: the panels of worn armor pieces it actually passes through (each with its own facing), then the
    /// profile plates covering the hit point.
    /// </summary>
    public IReadOnlyList<ArmorStackEntry> ArmorFor(in CharacterRayHit hit, Vector3 direction)
    {
        _sources.Clear();
        var pieceEntries = new List<ArmorStackEntry>();
        if (direction.LengthSquared() > 1e-10f)
        {
            Vector3 dir = Vector3.Normalize(direction);
            var from = hit.Point - (dir * PieceSearchDistance).ToDouble();
            _pieces.CollectPanels(hit.Target, from, dir, PieceSearchDistance + PieceInsideDepth, _panels);
            var through = new WornLayersHitEvent(hit, from, dir, PieceSearchDistance + PieceInsideDepth, _panels);
            foreach (var piece in _pieces.Worn(hit.Target)) EventBus.Raise(piece, ref through);
            ArmorPieceSystem.SortByDistance(_panels);
            foreach (var ph in _panels)
            {
                float integrity = 1f;
                if (ph.Piece.Has<ArmorPieceComponent>() && ph.Piece.Get<ArmorPieceComponent>().Integrity is { } pi && ph.Panel < pi.Length) integrity = pi[ph.Panel];
                pieceEntries.Add(new ArmorStackEntry(ph.Definition, integrity, ph.Normal));
                _sources.Add((ph.Piece, ph.Panel));
            }
        }
        ArmorAt(hit.Target, hit.Bone, hit.Collider.Zone, hit.Normal, keepSources: true);
        _stack.InsertRange(0, pieceEntries);
        return _stack;
    }

    /// <summary>Plates covering a hit, outermost first (editor preview, AI "where is it soft" queries).</summary>
    public IReadOnlyList<ArmorStackEntry> ArmorAt(Entity target, string bone, HitZone zone, Vector3 worldNormal) =>
        ArmorAt(target, bone, zone, worldNormal, keepSources: false);

    private IReadOnlyList<ArmorStackEntry> ArmorAt(Entity target, string bone, HitZone zone, Vector3 worldNormal, bool keepSources)
    {
        if (!keepSources) _sources.Clear();
        _stack.Clear();
        if (!target.Has<ArmorComponent>()) return _stack;
        ref var armor = ref target.Get<ArmorComponent>();
        var profile = armor.Profile.IsValid ? Proto.TryIndex<ArmorProfilePrototype>(armor.Profile.Id!) : null;
        if (profile == null) return _stack;
        if (armor.Integrity == null || armor.Integrity.Length != profile.Plates.Count)
        {
            armor.Integrity = new float[profile.Plates.Count];
            Array.Fill(armor.Integrity, 1f);
        }
        Vector3 local = LocalNormal(target, bone, worldNormal);
        DamageModel.CollectStack(profile, armor.Integrity, bone, zone, local, _stack);
        foreach (var e in _stack) _sources.Add((Entity.Null, profile.Plates.IndexOf(e.Plate)));
        return _stack;
    }

    public Vector3 LocalNormal(Entity target, string bone, Vector3 worldNormal)
    {
        if (!BoneMap(target).TryGetValue(bone, out var b)) return worldNormal;
        var rot = BoneColliderMath.ExtractRotation(b.Get<TransformComponent>().WorldMatrix);
        return Vector3.Transform(worldNormal, Quaternion.Inverse(rot));
    }

    public LayerMaterialPrototype? Material(string id) => Proto.TryIndex<LayerMaterialPrototype>(id);

    /// <summary>Resolves armor only (no body damage, no reaction): editor test shots and AI estimates. The dice are the wearer's.</summary>
    public DamageResult Evaluate(in DamageInput input, Vector3 surfaceNormal, IReadOnlyList<ArmorStackEntry> stack, HitZone zone, bool layered = false, Entity wearer = default)
    {
        var dice = BodyLayerSystem.DiceOf(wearer, input.BaseDamage);
        var result = DamageModel.Resolve(input, KindOf(input), surfaceNormal, stack, zone, _material ??= Material, _penetration ??= _ballistics.ComputePenetrationMmSq, ref dice, layered);
        BodyLayerSystem.Keep(wearer, dice);
        return result;
    }

    private Func<string, LayerMaterialPrototype?>? _material;
    private PenetrationMmSqFn? _penetration;
    private static readonly DamagePrototype Unknown = new() { ID = DamagePrototype.Crushing };

    /// <summary>The kind of damage a hit does until something stops it.</summary>
    private DamagePrototype KindOf(in DamageInput input) =>
        (input.Harm.IsValid ? Proto.TryIndex<DamagePrototype>(input.Harm.Id!) : null)
        ?? Proto.TryIndex<DamagePrototype>(NameOf(WoundRules.Of(input.Type, input.Sharpness, PenetrationOutcome.Unarmored))) ?? Unknown;

    // =========================================================================================================
    // Applying hits
    // =========================================================================================================

    /// <summary>Resolves a hit on a character: armor, wear, reaction, events (the body takes the damage from DamageDealtEvent).</summary>
    public AppliedHit ApplyHit(in CharacterRayHit hit, DamageInput input, Entity attacker = default)
    {
        Entity target = hit.Target;
        HitZone zone = hit.Collider.Zone;

        // 1. Defense: evasion, ducking, guard (see DefenseRules).
        var defender = DefenderOf(target, out var guard, hit.Point);
        // A winning strike already slipped this guard. Ducking and evasion still apply.
        if (input.IsMelee && SkeletonHierarchy.IsAlive(attacker) && attacker.Has<CombatActionComponent>())
        {
            ref readonly var action = ref attacker.Get<CombatActionComponent>();
            if (action.WonAgainst(target))
                defender.Blocking = false;
        }
        DefenseDetail detail = default;
        var defense = input.IgnoreGuard ? DefenseOutcome.None : DefenseRules.Resolve(defender, input, zone, out detail);
        LastDefense = detail;
        if (defense != DefenseOutcome.None)
        {
            var defended = new HitDefendedEvent(target, attacker, hit.Bone, defense, input.Type, input.Momentum);
            EventBus.Send(ref defended);
        }

        if (defense is DefenseOutcome.Evaded or DefenseOutcome.Ducked or DefenseOutcome.Parried)
            return Record(new AppliedHit(hit, new DamageResult { Outcome = PenetrationOutcome.Stopped, PlateWear = Array.Empty<float>() }, false, defense));

        // Halo-style body-hugging energy shield: intercepts hits on the wearer's real bone colliders before armor/flesh.
        if (_shields.TryInterceptHit(target, ref input, hit.Point, hit.Normal, out bool shieldAbsorbed, out _))
        {
            if (shieldAbsorbed)
            {
                var stopped = new DamageResult { Outcome = PenetrationOutcome.Stopped, Impulse = input.Momentum * 0.15f, PlateWear = Array.Empty<float>() };
                return Record(new AppliedHit(hit, stopped, false, defense));
            }
        }

        var part = _layers.PartOf(target, hit.Bone);
        bool layered = part != null;
        float kept = 1f; // of the hit, past the guard
        DamageResult result;
        IReadOnlyList<ArmorStackEntry> stack = Array.Empty<ArmorStackEntry>();
        HitFlags flags = HitFlags.None;
        bool resolved = false;
        result = default;

        if (defense is DefenseOutcome.Blocked or DefenseOutcome.GuardBroken && guard != null)
        {
            float absorb = defense == DefenseOutcome.GuardBroken ? guard.GuardAbsorb * 0.5f : guard.GuardAbsorb;
            if (detail.Rail != null) absorb = Math.Clamp(absorb * detail.RailAbsorb, 0f, 1f);
            if (guard.ShieldLayers.Count > 0 && input.Type != DamageType.Unarmed && input.Type != DamageType.Blunt)
            {
                // The shield is armor in front of the body: run the hit through its layers first.
                var shieldPlate = new ArmorPlateDefinition { Name = guard.ID, CoverageDegrees = 180f, Layers = guard.ShieldLayers };
                var shieldResult = Evaluate(input, -input.Direction, new[] { new ArmorStackEntry(shieldPlate, 1f) }, zone, layered, target);
                if (shieldResult.Outcome == PenetrationOutcome.Full)
                {
                    // Punched through the shield: continue into the body with what is left.
                    float keep = input.Type is DamageType.Ballistic or DamageType.Arrow ? shieldResult.ResidualVelocityMps / MathF.Max(1f, input.VelocityMps)
                        : shieldResult.BodyDamage / MathF.Max(1e-3f, input.BaseDamage * (layered ? 1f : DamageModel.ZoneMultiplier(zone)));
                    input.BaseDamage *= keep;
                    input.VelocityMps *= keep;
                }
                else
                {
                    result = shieldResult;
                    result.BodyDamage *= 1f - absorb;
                    result.Impulse = input.Momentum * (defense == DefenseOutcome.GuardBroken ? 1f : 1f - absorb * 0.6f);
                    result.PlateWear = Array.Empty<float>();
                    resolved = true;
                }
            }
            if (!resolved)
            {
                stack = ArmorFor(hit, input.Direction);
                result = Evaluate(input, hit.Normal, stack, zone, layered, target);
                kept = 1f - absorb;
                result.BodyDamage *= kept;
                if (defense == DefenseOutcome.Blocked) result.Impulse *= 1f - absorb * 0.6f;
                resolved = true;
            }
            if (defense == DefenseOutcome.Blocked) flags |= HitFlags.Blocked;
        }

        if (!resolved)
        {
            stack = ArmorFor(hit, input.Direction);
            result = Evaluate(input, hit.Normal, stack, zone, layered, target);
        }

        result.BodyDamage = LimbSystem.Absorb(target, hit.Bone, result.BodyDamage);
        ThroughLayers(hit, input, part, kept, ref result);

        // 2. Wear the plates and panels that took it.
        if (result.PlateWear is { Length: > 0 } && ReferenceEquals(stack, _stack))
        {
            float[]? profileIntegrity = target.Has<ArmorComponent>() ? target.Get<ArmorComponent>().Integrity : null;
            for (int i = 0; i < stack.Count && i < result.PlateWear.Length && i < _sources.Count; i++)
            {
                var (piece, index) = _sources[i];
                float[]? integrity = piece == Entity.Null ? profileIntegrity
                    : SkeletonHierarchy.IsAlive(piece) && piece.Has<ArmorPieceComponent>() ? piece.Get<ArmorPieceComponent>().Integrity : null;
                if (integrity != null && index >= 0 && index < integrity.Length)
                    integrity[index] = MathF.Max(0f, integrity[index] - result.PlateWear[i]);
            }
        }

        // 3. The body takes the damage (DamageDealtEvent: BodySystem's organs, CirculationSystem's bleeding, NerveSystem's
        //    pain). There are no hit points: the hit kills when it destroys the brain (BodySystem), and the reaction to it
        //    goes limp. A body that is already dead just takes the push.
        bool wasDead = BodySystem.IsDead(target);
        bool wasDying = _body.IsDeadOrDying(target);
        if (wasDead) flags |= HitFlags.Lethal;
        if (result.Glancing) flags |= HitFlags.Glancing;
        if (input.Contact) flags |= HitFlags.Contact;

        // 4. Reaction and events.
        Vector3 pushDir = result.Outcome == PenetrationOutcome.Ricochet ? -hit.Normal : input.Direction;
        var reactionEvent = new CharacterHitEvent(target, hit.Bone, hit.Point, pushDir, result.Impulse, result.BodyDamage, flags, result.Wound,
            CutAxisOf(input, hit.Normal), result.Bleeds);
        if (!wasDead || result.Impulse > 0f) EventBus.Send(ref reactionEvent);

        var dealt = new DamageDealtEvent(target, attacker, hit.Bone, zone, input.Type, result);
        EventBus.Send(ref dealt);

        // Exit wound on the far side of the bone collider when a ballistic/arrow projectile passes all the way through.
        // Fired AFTER DamageDealtEvent so BodySystem traces internal organs inward from the entry wound, not outward into air!
        bool isPlayerTarget = target.Has<Asswipe.Shared.Components.Movement.CombatMovementComponent>() &&
            target.Get<Asswipe.Shared.Components.Movement.CombatMovementComponent>().PlayerControlled;
        bool crowdFarHit = _gridTargets.Count > 40 && !isPlayerTarget &&
            Asswipe.Client.Context.RenderFrameContext.Eye != default &&
            (hit.Point - Asswipe.Client.Context.RenderFrameContext.Eye).LengthSquared > 14.0 * 14.0;
        bool throughBody = !crowdFarHit && input.Type is DamageType.Ballistic or DamageType.Arrow &&
            result.Outcome is PenetrationOutcome.Full or PenetrationOutcome.Unarmored &&
            result.BodyDamage > 0f &&
            (result.Layers != null ? result.Layers.ExitSpeed > 1f : result.ResidualVelocityMps > OverPenetrationSpeed);
        if (throughBody && TryExitPoint(hit, input.Direction, out var exitPoint))
        {
            var exitEvent = new CharacterHitEvent(target, hit.Bone, exitPoint, input.Direction, 0f,
                result.BodyDamage * 1.25f, flags & ~HitFlags.Lethal, result.Wound,
                CutAxisOf(input, -hit.Normal), result.Bleeds * 1.15f);
            EventBus.Send(ref exitEvent);
        }
        bool lethal = !wasDying && _body.IsDeadOrDying(target);
        if (lethal) SendLethal(target, hit.Bone, hit.Point, pushDir, result.BodyDamage);

        if (result.Layers is { Severed: true } && LimbConditionComponent.LimbOf(hit.Bone) is { } limb)
        {
            var severed = new LimbSeveredEvent(limb, hit.Bone, hit.Point, hit.Normal);
            EventBus.Raise(target, ref severed);
        }

        // Blades that bounce off hard armor (or a shield) jar the attacker.
        if (result.Recoil >= 0.5f && SkeletonHierarchy.IsAlive(attacker))
        {
            var recoil = new HitDefendedEvent(target, attacker, hit.Bone, DefenseOutcome.None, input.Type, input.Momentum * result.Recoil);
            EventBus.Send(ref recoil);
        }

        return Record(new AppliedHit(hit, result, lethal, defense));
    }

    /// <summary>What got past the armor goes through the layers of the body part, which decide what it does there.</summary>
    private void ThroughLayers(in CharacterRayHit hit, in DamageInput input, BodyPartPrototype? part, float kept, ref DamageResult result)
    {
        bool through = result.Outcome is PenetrationOutcome.Full or PenetrationOutcome.Unarmored;
        result.Harm = (through && input.Harm.IsValid ? Proto.TryIndex<DamagePrototype>(input.Harm.Id!) : null) ?? Proto.TryIndex<DamagePrototype>(NameOf(result.Wound));
        if (result.Harm is not { } harm) return;
        result.Wound = harm.Wound;
        if (part == null || result.BodyDamage <= 0f) return;

        Vector3 side = LocalNormal(hit.Target, hit.Bone, hit.Normal);
        float obliquity = DamageModel.ObliquityOf(input.Direction, hit.Normal);
        if (through && input.HasAmmo && _layers.Skips(hit.Target, hit.Bone, part, input, result.ResidualVelocityMps, side, ref obliquity))
        {
            DamageModel.Ricochet(input, input.Direction, hit.Normal, obliquity, ref result);
            result.BodyDamage *= kept;
            through = false;
            Crushes(ref result);
        }
        if (through && input.HasAmmo && input.Shot.Harm != null && BoneMap(hit.Target).TryGetValue(hit.Bone, out var bone) && SkeletonHierarchy.IsAlive(bone))
        {
            var pose = BoneColliderMath.GetWorldPose(bone.Get<TransformComponent>().WorldMatrix, hit.Collider);
            var shot = input.Shot with { Ammo = input.Ammo, Speed = result.ResidualVelocityMps * MathF.Sqrt(MathF.Max(0f, kept)) };
            result.Layers = _layers.Shot(hit.Target, hit.Bone, part, shot, LayerModel.PathThrough(part, hit.Collider, pose, hit.Point, input.Direction, hit.Normal));
            result.ResidualVelocityMps = result.Layers.ExitSpeed;
        }
        else result.Layers = _layers.Blow(hit.Target, hit.Bone, part, result.Harm ?? harm, result.BodyDamage, side);
        if (result.Layers.Held) Crushes(ref result);
        result.BodyDamage = result.Layers.Total;
    }

    /// <summary>It didn't open the skin.</summary>
    private void Crushes(ref DamageResult result)
    {
        result.Harm = Proto.TryIndex<DamagePrototype>(DamagePrototype.Crushing);
        result.Wound = WoundKind.Crushing;
    }

    /// <summary>The kind of damage that leaves a wound, when a hit names none itself.</summary>
    private static string NameOf(WoundKind wound) => wound switch
    {
        WoundKind.Piercing => nameof(WoundKind.Piercing),
        WoundKind.Hacking => nameof(WoundKind.Hacking),
        _ => DamagePrototype.Crushing
    };

    /// <summary>Which way a cut runs along the skin: the edge's travel, flattened onto the surface (else across the blow, level).</summary>
    private static Vector3 CutAxisOf(in DamageInput input, Vector3 normal)
    {
        Vector3 n = normal.LengthSquared() > 1e-6f ? Vector3.Normalize(normal) : -input.Direction;
        Vector3 along = input.Motion - Vector3.Dot(input.Motion, n) * n;
        if (along.LengthSquared() < 0.25f) along = Vector3.Cross(n, Vector3.UnitY); // a level cut across the blow
        return along.LengthSquared() > 1e-6f ? Vector3.Normalize(along) : Vector3.Zero;
    }

    private AppliedHit Record(AppliedHit applied)
    {
        RecentHits.Add(applied);
        if (RecentHits.Count > 32) RecentHits.RemoveAt(0);
        return applied;
    }

    /// <summary>Guard, duck and evasion state of a character (from CombatAction, CombatMovement and hands).</summary>
    public DefenderState DefenderOf(Entity target, out CombatWeaponPrototype? guard, Vector3D<double>? hitPoint = null)
    {
        guard = null;
        var state = new DefenderState { Facing = Vector3.Transform(Vector3.UnitZ, target.Get<TransformComponent>().Rotation) };
        if (hitPoint.HasValue)
        {
            // Physical guard: the active block zone and the guarding weapons' rails (see DefenseRules).
            state.HasHitPoint = true;
            state.HitPoint = hitPoint.Value;
            var frame = Asswipe.Shared.Animation.PoseAuthoring.GetRigFrame(target);
            state.RigOrigin = frame.Origin;
            state.RigRotation = frame.Rotation;
            if (target.Has<BlockZonesComponent>())
            {
                ref var zones = ref target.Get<BlockZonesComponent>();
                if (zones.Active >= 0 && zones.Active < zones.Zones.Count) state.ActiveZone = zones.Zones[zones.Active];
            }
            state.Rails = _heldWeapons.Rails(target);
        }
        if (target.Has<CombatMovementComponent>())
        {
            ref var m = ref target.Get<CombatMovementComponent>();
            state.Evading = m.Evading;
            state.Ducking = m.IsLow; // crouched past half way, a quick duck or a back roll
        }
        if (target.Has<CombatActionComponent>())
        {
            ref var action = ref target.Get<CombatActionComponent>();
            state.Ducking |= action.Ducking;
            // The guard counts once it is up (it rises at the defender's agility), so a slow guard can be too late.
            state.Blocking = action.Blocking && !action.Staggered && action.GuardRaise >= 0.999f && ActRules.CanAct(target, ActKind.Guard);
            state.BlockTime = action.BlockTime;
        }
        if (target.Has<NaturalWeaponsComponent>())
        {
            var weapons = new WeaponView(target);
            CombatWeaponPrototype? inHand = null;
            if (weapons.Current >= 0 && weapons.Current < weapons.Count && !weapons.ThrownAt(weapons.Current))
                inHand = Proto.TryIndex<CombatWeaponPrototype>(weapons.IdAt(weapons.Current) ?? string.Empty);
            var off = NaturalWeaponsComponent.OffhandOf(target);
            if (off.IsValid && !(inHand?.TwoHanded ?? false)) guard = Proto.TryIndex<CombatWeaponPrototype>(off.Id!);
            guard ??= inHand;
            var un = NaturalWeaponsComponent.UnarmedOf(target);
            if (guard == null && un.IsValid) guard = Proto.TryIndex<CombatWeaponPrototype>(un.Id!);
        }
        state.Guard = guard;
        return state;
    }

    /// <summary>
    /// Fires a projectile along a line. Hits the first character's colliders; a round that goes fully through the armor
    /// with enough speed passes through the body and continues to the next character.
    /// </summary>
    public List<AppliedHit> Fire(Vector3D<double> origin, Vector3 direction, DamageInput input, Entity shooter = default, float maxDistance = 500f) =>
        Fire([new LinePiece(origin, Vector3.Normalize(direction), maxDistance, 0f, Quaternion.Identity)], input, shooter);

    /// <summary>The same along a path that goes through wormholes.</summary>
    public List<AppliedHit> Fire(IReadOnlyList<LinePiece> path, DamageInput input, Entity shooter = default)
    {
        var hits = new List<AppliedHit>();
        Entity ignore = shooter;
        foreach (var piece in path)
        {
            if (!FirePiece(piece, ref input, shooter, ignore, hits)) break;
            ignore = default; // it can come back at whoever fired it
        }
        return hits;
    }

    /// <summary>False when the round stops on this piece.</summary>
    private bool FirePiece(in LinePiece piece, ref DamageInput input, Entity shooter, Entity ignore, List<AppliedHit> hits)
    {
        var origin = piece.Origin;
        Vector3 dir = piece.Direction;
        var crossed = new HashSet<(Entity Target, string Bone)>();
        float left = piece.Length;
        while (hits.Count < MaxTargetsPerShot && input.VelocityMps > 1f)
        {
            if (!TraceShot(origin, dir, left, out var hit, out var localDir, ignore, crossed)) return true;
            var applied = ApplyHit(hit, input.WithDirection(localDir), shooter);
            hits.Add(applied);
            if (!ContinueShot(ref input, applied.Result)) return false;
            crossed.Add((hit.Target, hit.Bone));
            left -= hit.Distance;
            origin += (dir * hit.Distance).ToDouble();
        }
        return false;
    }

    /// <summary>Finds the far-side exit point where a penetrating shot leaves <paramref name="hit"/>'s bone collider.</summary>
    private bool TryExitPoint(in CharacterRayHit hit, Vector3 direction, out Vector3D<double> exitPoint)
    {
        exitPoint = default;
        if (direction.LengthSquared() < 1e-6f) return false;
        Vector3 dir = Vector3.Normalize(direction);
        if (!BoneMap(hit.Target).TryGetValue(hit.Bone, out var bone) || !SkeletonHierarchy.IsAlive(bone)) return false;
        var pose = BoneColliderMath.GetWorldPose(bone.Get<TransformComponent>().WorldMatrix, hit.Collider);
        const float farProbe = 1.2f;
        var probeStart = hit.Point + (dir * farProbe).ToDouble();
        if (!BoneColliderMath.Raycast(hit.Collider, pose, probeStart, -dir, farProbe, out var backHit, 0f)) return false;
        if ((backHit.Point - hit.Point).LengthSquared < 0.015 * 0.015) return false;
        exitPoint = backHit.Point;
        return true;
    }

    // LayerModel already charges both the inward and outward path. Only unlayered bodies
    // need the approximate exit penalty.
    public bool ContinueShot(ref DamageInput input, in DamageResult result)
    {
        float speed = result.ResidualVelocityMps;
        if (result.Layers == null)
        {
            if (result.Outcome is not (PenetrationOutcome.Full or PenetrationOutcome.Unarmored) ||
                input.Type != DamageType.Ballistic || speed <= OverPenetrationSpeed) return false;
            speed *= BodyExitSpeedFactor;
        }
        if (!(speed > 1f)) return false;
        speed = MathF.Min(speed, input.VelocityMps);
        input.BaseDamage *= MathF.Sqrt(speed / input.VelocityMps);
        input.VelocityMps = speed;
        return true;
    }

    /// <summary>
    /// Melee or thrown hit on a specific bone: finds the collider surface facing the attacker (or along
    /// <paramref name="direction"/>) and applies it. Returns false when the target has no collider for the bone.
    /// </summary>
    public bool Strike(Entity target, string bone, DamageInput input, Vector3 direction, out AppliedHit applied, Entity attacker = default)
    {
        applied = default;
        var profile = ProfileOf(target);
        var def = profile?.Find(bone);
        if (def == null || !BoneMap(target).TryGetValue(bone, out var b)) return false;

        Vector3 dir = Vector3.Normalize(direction);
        var pose = BoneColliderMath.GetWorldPose(b.Get<TransformComponent>().WorldMatrix, def);
        var origin = pose.Center - (dir * 3f).ToDouble();
        CharacterRayHit hit;
        if (BoneColliderMath.Raycast(def, pose, origin, dir, 6f, out var h, 0.02f))
            hit = new CharacterRayHit(target, bone, def, h.Point, h.Normal, h.Distance);
        else
            hit = new CharacterRayHit(target, bone, def, pose.Center, -dir, 3f);

        applied = ApplyHit(hit, input.WithDirection(dir), attacker);
        return true;
    }

    /// <summary>
    /// The hit killed (BodySystem queued the death): the body goes limp now, with the hit's push already applied by the
    /// reaction that came before. BodySystem adds <see cref="DeadComponent"/> at its next update.
    /// </summary>
    public static void SendLethal(Entity target, string bone, Vector3D<double> point, Vector3 direction, float damage)
    {
        var lethal = new CharacterHitEvent(target, bone, point, direction, 0f, damage, HitFlags.Lethal);
        EventBus.Send(ref lethal);
    }

    /// <summary>Repairs a character's armor (respawn, editor reset). Healing the body is BodySystem.Restore and friends.</summary>
    public void Restore(Entity target)
    {
        if (target.Has<ArmorComponent>() && target.Get<ArmorComponent>().Integrity is { } integrity)
            Array.Fill(integrity, 1f);
        foreach (var piece in _pieces.Worn(target))
            if (piece.Get<ArmorPieceComponent>().Integrity is { } pi) Array.Fill(pi, 1f);
    }
}

