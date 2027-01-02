using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Context;
using Asswipe.Client.Graphics.Passes;
using Asswipe.Client.Systems.Spills;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Physics;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Movement;
using Asswipe.Shared.Prototypes;
using Asswipe.Shared.Systems.Gravity;
using Asswipe.Shared.Systems.Ground;
using Asswipe.Shared.Systems.Ocean;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Body;

/// <summary>
/// Dynamic MGS Delta / RDR2-style world surface coating, immersion washing, and dripping for characters and their
/// worn clothing (<see cref="BodyDamageTextures"/> 2-layer coating stack + <see cref="BloodFlowPass"/>):
/// <list type="bullet">
/// <item><b>Crawling / rolling / sliding / ragdolling</b> on mud, wet shores, dirt, or snow stamps organic mud/dirt/snow
/// clumps onto contacting bones (knees, elbows, torso, hips, head) on both skin and worn clothing, and emits slow viscous
/// mud runoff parcels that creep and drip off.</item>
/// <item><b>Wading / swimming / falling into water or fluid puddles</b> washes conflicting coatings (mud, dirt, blood, snow)
/// off every submerged bone on both skin and clothing, replacing them with the immersing fluid (water washes clean; falling
/// into a deep blood or oil puddle washes mud/water off and coats you in that fluid instead).</item>
/// <item><b>Emerging from water or deep mud</b> triggers live <see cref="BloodFlowPass"/> runoff parcels across shoulders,
/// chest, hips, and legs so visible water and mud droplets run down the body and drip onto the ground.</item>
/// </list>
/// Runs throttled (~10 Hz) only for nearby characters within 14 m of the camera, keeping CPU overhead near zero.
/// </summary>
public sealed class BodySurfaceCoatingSystem : EntitySystem
{
    [Dependency] private BodyDamageSystem _damage = default!;
    [Dependency] private GroundSystem _ground = default!;
    [Dependency] private SeaSystem _sea = default!;
    [Dependency] private GravitySystem _gravity = default!;
    [Dependency] private SpillSyncSystem _spills = default!;

    public override ExecutionPhase Phase => ExecutionPhase.PostPhysics;
    public override int Order => 52; // right after SkinFluidSystem (49) & BodyDamageSystem

    private static readonly QueryDescription Characters = new QueryDescription()
        .WithAll<CombatMovementComponent, TransformComponent>();

    private static readonly string[] FullContactBones =
        ["hips", "chest", "forearm.L", "forearm.R", "shin.L", "shin.R", "foot.L", "foot.R", "head"];
    private static readonly string[] WalkContactBones =
        ["foot.L", "foot.R", "shin.L", "shin.R"];
    private static readonly string[] DripSourceBones =
        ["chest", "hips", "forearm.L", "forearm.R", "shin.L", "shin.R"];

    private sealed class CoatState
    {
        public float DripTimer;
        public string DripFluid = BodyDamageSystem.Water;
        public float DripAccum;
        public float MudAccum;
        public bool WasSubmerged;
        public bool WasMuddy;
    }

    private readonly Dictionary<Entity, CoatState> _states = new();
    private readonly List<Entity> _bodies = new();
    private readonly List<Entity> _clothScratch = new();
    private float _tickAccum;
    private int _cleanCounter;

    /// <summary>Maximum distance from camera (m) to run terrain/water coating probes.</summary>
    public float MaxRange = 14f;
    /// <summary>Update cadence (seconds between coating samples).</summary>
    public float TickInterval = 0.10f;

    public override void Update(float deltaTime)
    {
        if (deltaTime <= 0f || !_damage.PaintOnHit) return;
        float dt = MathF.Min(deltaTime, 0.1f);
        _tickAccum += dt;
        if (_tickAccum < TickInterval) return;
        float stepDt = _tickAccum;
        _tickAccum = 0f;

        if ((++_cleanCounter & 63) == 0 && _states.Count > 0)
        {
            foreach (var gone in _states.Keys.Where(e => !SkeletonHierarchy.IsAlive(e)).ToList())
                _states.Remove(gone);
        }

        var eye = RenderFrameContext.Eye;
        bool hasEye = eye != default;
        double maxRangeSq = (double)MaxRange * MaxRange;

        _bodies.Clear();
        Core.World.Query(in Characters, (Entity e, ref TransformComponent t) =>
        {
            if (hasEye && (t.Position - eye).LengthSquared > maxRangeSq) return;
            _bodies.Add(e);
        });

        for (int i = 0; i < _bodies.Count; i++)
            StepCharacter(_bodies[i], stepDt);
    }

    private void StepCharacter(Entity body, float dt)
    {
        if (!SkeletonHierarchy.IsAlive(body) || !_damage.IsPaintable(body)) return;
        ref readonly var move = ref body.Get<CombatMovementComponent>();
        var rootPos = body.Get<TransformComponent>().Position;
        var up = _gravity.UpAt(rootPos);
        var bones = SkeletonHierarchy.BoneMap(body);
        if (bones.Count == 0) return;

        if (!_states.TryGetValue(body, out var state))
            _states[body] = state = new CoatState();

        bool ragdolled = body.Has<RagdollComponent>() && body.Get<RagdollComponent>().PhysicsWeight > 0.25f;
        bool lowBodyContact = ragdolled
            || move.CrawlWeight > 0.25f
            || move.IsRolling
            || move.CrawlBarrelRolling
            || move.LocoAction is LocomotionAction.CrouchSlide or LocomotionAction.DolphinDive;

        float speed = move.Velocity.Length();
        bool moving = speed > 0.25f || move.IsRolling || move.CrawlBarrelRolling;

        // 1. Sea / river water immersion washing (bone-accurate: wading washes legs, swimming/crawling washes whole body!)
        int submergedCount = 0;
        var seaAtRoot = _sea.NearInto(rootPos, 2.5f, waves: true);
        float rootOverSea = seaAtRoot is { } nearRoot ? nearRoot.At(rootPos, waves: true).Over : float.PositiveInfinity;
        bool nearWaterShore = rootOverSea < 1.8f;

        if (rootOverSea < 2.2f)
        {
            for (int b = 0; b < FullContactBones.Length; b++)
            {
                if (!TryBonePos(bones, FullContactBones[b], out var bp)) continue;
                var sp = _sea.Into(bp, waves: true);
                if (sp is { Over: < 0.06f })
                {
                    submergedCount++;
                    float washAmt = Math.Clamp(0.45f + dt * 2.2f, 0.35f, 0.95f);
                    _damage.WashAt(body, bp, 0.24f, BodyDamageTextures.FluidWater, washAmt, maxSnap: 0.36f);
                }
            }
        }

        // Emerging from water -> emit dripping water runoff parcels across shoulders, chest, hips, legs!
        bool submergedNow = submergedCount >= 2 || move.Mode == MovementMode.Swim;
        if (state.WasSubmerged && !submergedNow)
        {
            state.DripTimer = 4.5f;
            state.DripFluid = BodyDamageSystem.Water;
            state.DripAccum = 0.25f;
        }
        state.WasSubmerged = submergedNow;

        // 2. Fluid puddles / spills on the floor (falling or rolling into a blood/oil/water puddle washes & coats in THAT fluid!)
        if (lowBodyContact || moving)
        {
            CheckPuddleImmersion(body, bones, rootPos, lowBodyContact, dt, state);
        }

        // 3. Terrain contact coating (crawling/rolling/sliding/ragdoll = full body mud/dirt/snow; walking on wet bank = muddy boots/shins!)
        if (!submergedNow && (lowBodyContact || (nearWaterShore && moving && move.Grounded)))
        {
            var cover = _ground.CoverAt(rootPos, up);
            if (cover != null)
            {
                bool wetMud = nearWaterShore
                    || cover == GroundLayer.LeafLitter
                    || (cover is GroundLayer.Soil or GroundLayer.Grass && rootOverSea < 3.5f);
                bool isSnow = cover == GroundLayer.Snow;
                bool isMudOrSoil = cover is GroundLayer.Soil or GroundLayer.Grass or GroundLayer.LeafLitter or GroundLayer.Sand;

                if (isMudOrSoil || isSnow)
                {
                    string[] probeBones = lowBodyContact ? FullContactBones : WalkContactBones;
                    float rate = lowBodyContact
                        ? (move.IsRolling || move.CrawlBarrelRolling ? 0.55f : (moving ? 0.34f : 0.14f))
                        : 0.12f;
                    float amt = Math.Clamp(rate * (dt / TickInterval), 0.05f, 0.55f);
                    float radius = lowBodyContact ? 0.20f : 0.12f;
                    int coated = 0;

                    for (int b = 0; b < probeBones.Length; b++)
                    {
                        if (!TryBonePos(bones, probeBones[b], out var bp)) continue;
                        // Only coat bones that are physically close to the ground surface (< 0.45 m when crawling/rolling, < 0.28 m walking)
                        double heightAbove = _ground.Over(bp);
                        double maxH = lowBodyContact ? 0.48 : 0.30;
                        if (heightAbove > maxH || heightAbove < -0.5) continue;

                        if (isSnow)
                        {
                            BodyDamageSystem.Stroke[] snowStrokes = [BodyDamageSystem.Stroke.Snow(radius, amt)];
                            _damage.PaintHit(body, bp, 0.28f, snowStrokes);
                            _damage.PaintWornClothing(body, bp, bp, 0.34f, snowStrokes);
                        }
                        else if (wetMud)
                        {
                            _damage.PaintWetMud(body, bp, radius, mudAmount: amt, waterAmount: amt * 1.15f);
                            coated++;
                        }
                        else
                        {
                            BodyDamageSystem.Stroke[] dirtStrokes = [BodyDamageSystem.Stroke.Dirt(radius, amt * 0.85f)];
                            _damage.PaintHit(body, bp, 0.28f, dirtStrokes);
                            _damage.PaintWornClothing(body, bp, bp, 0.34f, dirtStrokes);
                        }
                    }

                    if (coated > 0 && wetMud)
                    {
                        state.WasMuddy = true;
                        state.MudAccum += dt;
                        // Slowly drip thick viscous mud off the body after rolling/crawling in swamp mud!
                        if (state.MudAccum >= 0.65f)
                        {
                            state.MudAccum = 0f;
                            state.DripTimer = MathF.Max(state.DripTimer, 2.5f);
                            state.DripFluid = BodyDamageSystem.Mud;
                        }
                    }
                }
            }
        }
        else if (state.WasMuddy && !lowBodyContact && !submergedNow)
        {
            // Stood up out of wet mud -> emit a burst of slow muddy runoff drips!
            state.WasMuddy = false;
            state.DripTimer = MathF.Max(state.DripTimer, 3.0f);
            state.DripFluid = BodyDamageSystem.Mud;
            state.DripAccum = 0.25f;
        }

        // 4. Emit live GPU runoff parcels (Water or viscous Mud) so real droplets stream down & drip off skin and clothing!
        if (state.DripTimer > 0f && _damage.BloodFlow)
        {
            state.DripTimer = MathF.Max(0f, state.DripTimer - dt);
            state.DripAccum += dt;
            float interval = state.DripFluid == BodyDamageSystem.Mud ? 0.55f : 0.32f;
            if (state.DripAccum >= interval)
            {
                state.DripAccum = 0f;
                float litres = state.DripFluid == BodyDamageSystem.Mud ? 0.0022f : 0.0038f;
                EmitRunoff(body, bones, state.DripFluid, litres);
            }
        }
    }

    private void CheckPuddleImmersion(Entity body, Dictionary<string, Entity> bones, in Vector3D<double> rootPos, bool lowBodyContact, float dt, CoatState state)
    {
        float probeRadiusSq = lowBodyContact ? 1.15f * 1.15f : 0.55f * 0.55f;
        foreach (var (_, look) in _spills.Known())
        {
            if (look.Holds.Length == 0) continue;
            var lookAt = look.At.ToDouble();
            if ((lookAt - rootPos).LengthSquared > probeRadiusSq) continue;

            // Pick the dominant fluid in the puddle
            string dominant = look.Holds[0].Fluid;
            float domLitres = look.Holds[0].Litres;
            for (int k = 1; k < look.Holds.Length; k++)
                if (look.Holds[k].Litres > domLitres) { dominant = look.Holds[k].Fluid; domLitres = look.Holds[k].Litres; }
            if (domLitres < 0.02f) continue;

            byte fluidType = _damage.TypeOf(dominant);
            if (fluidType == BodyDamageTextures.FluidNone) continue;

            string[] probeBones = lowBodyContact ? FullContactBones : WalkContactBones;
            float amt = Math.Clamp(0.32f * (dt / TickInterval), 0.10f, 0.70f);
            bool hitAny = false;
            for (int b = 0; b < probeBones.Length; b++)
            {
                if (!TryBonePos(bones, probeBones[b], out var bp)) continue;
                if ((bp - lookAt).LengthSquared > 0.45 * 0.45) continue;
                // Falling into ANY fluid washes away previous mud/blood/water there and coats in THAT fluid!
                _damage.WashAt(body, bp, lowBodyContact ? 0.22f : 0.12f, fluidType, amt, maxSnap: 0.34f);
                hitAny = true;
            }
            if (hitAny && lowBodyContact)
            {
                state.DripTimer = MathF.Max(state.DripTimer, 2.5f);
                state.DripFluid = dominant;
            }
        }
    }

    private void EmitRunoff(Entity body, Dictionary<string, Entity> bones, string fluid, float litres)
    {
        _damage.CollectWornClothing(body, _clothScratch);
        int pick = (int)(Math.Abs(body.Id * 31 + Environment.TickCount) % DripSourceBones.Length);
        for (int k = 0; k < 2; k++)
        {
            string boneName = DripSourceBones[(pick + k * 3) % DripSourceBones.Length];
            if (!TryBonePos(bones, boneName, out var bp)) continue;
            if (_damage.TryFindSkin(body, bp, out var skinAt))
                _damage.AddFluid(body, skinAt, fluid, litres);
            // Also drip off worn clothing (e.g. drenched jeans/shirts/mail skirts)!
            for (int c = 0; c < _clothScratch.Count; c++)
            {
                var cloth = _clothScratch[c];
                if (_damage.TryFindSkin(cloth, bp, out var clothAt))
                    _damage.AddFluid(cloth, clothAt, fluid, litres * 0.7f);
            }
        }
    }

    private static bool TryBonePos(Dictionary<string, Entity> bones, string name, out Vector3D<double> pos)
    {
        pos = default;
        if (!bones.TryGetValue(name, out var bone) || !SkeletonHierarchy.IsAlive(bone) || !bone.Has<TransformComponent>())
            return false;
        var wm = bone.Get<TransformComponent>().WorldMatrix;
        pos = (wm.M44 != 0.0 ? wm : SkeletonHierarchy.ComputeWorldMatrix(bone)).GetTranslation();
        return true;
    }
}
