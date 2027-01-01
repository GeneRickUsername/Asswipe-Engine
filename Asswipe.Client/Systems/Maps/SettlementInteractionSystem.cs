using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Engine;
using Asswipe.Client.Graphics;
using Asswipe.Client.Managers;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Graphics;
using Asswipe.Shared.Components.Maps;
using Asswipe.Shared.Components.Mesh;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Physics;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Systems.Maps;
using Asswipe.Systems.Physics;
using BepuPhysics;
using Silk.NET.Input;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Maps;

/// <summary>
/// Drives runtime interactivity for settlement buildings so every structure is genuinely enterable and destructible:
/// <list type="bullet">
/// <item><b>Hinged Doors</b>: press <c>E</c> to open/close, or walk/sprint/get thrown into a door to swing it open physically.</item>
/// <item><b>Breakable Glass Windows</b>: any fast-moving character, ragdoll, or thrown physics body crashing into a
/// <see cref="BreakableWindowComponent"/> shatters the glass, drops its static blocker, and bursts out refractive glass shards.</item>
/// </list>
/// </summary>
public sealed class SettlementInteractionSystem : EntitySystem
{
    [Dependency] private BepuPhysicsSystem _bepu = default!;
    [Dependency] private VulkanMeshManager _meshes = default!;
    [Dependency] private MapSystem _maps = default!;

    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;
    public override int Order => -125;

    private static readonly QueryDescription DoorsQuery = new QueryDescription().WithAll<SettlementDoorComponent, TransformComponent>();
    private static readonly QueryDescription WindowsQuery = new QueryDescription().WithAll<BreakableWindowComponent, TransformComponent>();
    private static readonly QueryDescription ShardsQuery = new QueryDescription().WithAll<GlassShardComponent, TransformComponent>();
    private static readonly QueryDescription MoversQuery = new QueryDescription().WithAll<CombatMovementComponent, TransformComponent>();
    private static readonly QueryDescription BodiesQuery = new QueryDescription().WithAll<RigidBodyComponent, TransformComponent>();

    private readonly List<(Vector3D<double> Pos, Vector3 Vel, bool IsPlayer)> _movers = new(64);
    private readonly List<(Entity Entity, Vector3 ImpactVel)> _shatterQueue = new(8);
    private readonly List<Entity> _expiredShards = new(32);
    private uint _shardMeshId;
    private readonly List<MaterialSlot> _shardMaterial = new()
    {
        new(SurfaceMaterial.Glass, new Vector3(0.75f, 0.90f, 0.94f), Vector3.One, Vector3.One, dirty: 0.04f) { Ior = 1.08f }
    };

    public override void Update(float deltaTime)
    {
        if (deltaTime <= 0f) return;
        float dt = MathF.Min(deltaTime, 0.05f);

        // 1. Gather moving characters & fast dynamic rigid bodies (ragdolls, thrown limbs, weapons, props)
        _movers.Clear();
        Core.World.Query(in MoversQuery, (Entity e, ref CombatMovementComponent cm, ref TransformComponent tr) =>
        {
            bool isPlayer = e.Has<PlayerComponent>();
            _movers.Add((tr.Position + Vector3.UnitY.ToDouble() * 0.95, cm.Velocity, isPlayer));
        });
        Core.World.Query(in BodiesQuery, (Entity _, ref RigidBodyComponent rb, ref TransformComponent tr) =>
        {
            if (!rb.IsCreated || rb.MotionKind != RigidBodyMotionKind.Dynamic) return;
            var vel = _bepu.GetVelocity(rb.Handle).Linear;
            if (vel.LengthSquared() > 4.0f) // > 2 m/s fast moving physics body
                _movers.Add((tr.Position, vel, false));
        });

        bool interactPressed = Input.IsKeyPressed(Key.E);

        // 2. Update hinged doors (E toggle + physical push-through + spring swing + static collider toggle)
        Entity closestDoor = Entity.Null;
        double closestDoorDistSq = 2.9 * 2.9;
        if (interactPressed && _movers.Count > 0)
        {
            Vector3D<double> playerPos = default;
            bool hasPlayer = false;
            foreach (var m in _movers) if (m.IsPlayer) { playerPos = m.Pos; hasPlayer = true; break; }
            if (hasPlayer)
            {
                Core.World.Query(in DoorsQuery, (Entity e, ref SettlementDoorComponent d, ref TransformComponent _) =>
                {
                    var mid = d.HingePosition + Vector3.Transform(new Vector3(d.Width * 0.5f, d.Height * 0.5f, 0f), d.BaseRotation).ToDouble();
                    double d2 = (mid - playerPos).LengthSquared;
                    if (d2 < closestDoorDistSq) { closestDoorDistSq = d2; closestDoor = e; }
                });
            }
        }

        Core.World.Query(in DoorsQuery, (Entity e, ref SettlementDoorComponent d, ref TransformComponent tr) =>
        {
            if (e == closestDoor)
            {
                d.IsOpen = !d.IsOpen;
                d.TargetAngle = d.IsOpen ? 1.72f : 0f; // swings cleanly inward ~98 degrees
            }

            // Physical push-through: walking/sprinting/getting thrown against a closed/ajar door swings it wide open!
            if (_movers.Count > 0 && MathF.Abs(d.OpenAngle) < 1.25f)
            {
                var leafCenter = d.HingePosition + Vector3.Transform(new Vector3(d.Width * 0.5f, d.Height * 0.5f, 0f), tr.Rotation).ToDouble();
                var doorNormal = Vector3.Transform(Vector3.UnitZ, tr.Rotation);
                foreach (var m in _movers)
                {
                    if ((m.Pos - leafCenter).LengthSquared > 1.35 * 1.35) continue;
                    float spd = m.Vel.Length();
                    if (spd < 0.65f) continue;
                    float pushDot = Vector3.Dot(m.Vel, doorNormal);
                    // Positive pushDot (+Z outward) swings outward (-1.72 rad); negative pushDot (-Z inward) swings inward (+1.72 rad)
                    d.IsOpen = true;
                    d.TargetAngle = pushDot >= 0f ? -1.72f : 1.72f;
                    d.AngularVelocity += (pushDot >= 0f ? -1f : 1f) * MathF.Min(6.5f, spd * 1.2f);
                    break;
                }
            }

            // Integrate spring-damped door swing
            float diff = d.TargetAngle - d.OpenAngle;
            if (MathF.Abs(diff) > 0.002f || MathF.Abs(d.AngularVelocity) > 0.005f)
            {
                d.AngularVelocity += diff * 26f * dt;
                d.AngularVelocity *= MathF.Exp(-8.5f * dt);
                d.OpenAngle = Math.Clamp(d.OpenAngle + d.AngularVelocity * dt, -1.85f, 1.85f);

                tr.Rotation = Quaternion.Normalize(d.BaseRotation * Quaternion.CreateFromAxisAngle(Vector3.UnitY, d.OpenAngle));
                if (!e.Has<TransformDirtyComponent>()) AddComponent(e, new TransformDirtyComponent());

                // Remove blocking static collider once swung past 22 deg so characters & ragdolls pass effortlessly; restore when shut!
                if (MathF.Abs(d.OpenAngle) > 0.38f && d.StaticHandleValue >= 0)
                {
                    _bepu.RemoveStatic(new StaticHandle(d.StaticHandleValue));
                    d.StaticHandleValue = -1;
                }
                else if (MathF.Abs(d.OpenAngle) < 0.14f && !d.IsOpen && d.StaticHandleValue < 0)
                {
                    var leafCenter = d.HingePosition + Vector3.Transform(new Vector3(d.Width * 0.5f, d.Height * 0.5f, 0f), d.BaseRotation).ToDouble();
                    var h = _bepu.AddStaticBox(leafCenter, d.BaseRotation, new Vector3(d.Width, d.Height, 0.12f));
                    _bepu.SetStaticOwner(h, e);
                    d.StaticHandleValue = h.Value;
                }
            }
        });

        // 3. Check breakable refractive glass windows for violent impacts (thrown bodies, ragdolls, fast sprints, strikes)
        _shatterQueue.Clear();
        if (_movers.Count > 0)
        {
            Core.World.Query(in WindowsQuery, (Entity e, ref BreakableWindowComponent w, ref TransformComponent _) =>
            {
                if (w.Broken) return;
                if (w.Health <= 0f)
                {
                    _shatterQueue.Add((e, Vector3.Transform(Vector3.UnitZ, w.Rotation) * 3.5f));
                    return;
                }

                float hitR = MathF.Max(w.Width, w.Height) * 0.55f + 0.45f;
                double hitR2 = hitR * hitR;
                foreach (var m in _movers)
                {
                    if ((m.Pos - w.Center).LengthSquared > hitR2) continue;
                    float spd = m.Vel.Length();
                    if (spd < 2.5f) continue;

                    // Local box check around the thin glass plane
                    var local = Vector3.Transform((m.Pos - w.Center).ToFloat(), Quaternion.Conjugate(w.Rotation));
                    if (MathF.Abs(local.X) <= w.Width * 0.55f + 0.35f &&
                        MathF.Abs(local.Y) <= w.Height * 0.55f + 0.35f &&
                        MathF.Abs(local.Z) <= 0.65f)
                    {
                        _shatterQueue.Add((e, m.Vel));
                        break;
                    }
                }
            });
        }

        foreach (var (winEnt, impactVel) in _shatterQueue)
            ShatterWindow(winEnt, impactVel);

        // 4. Step tumbling refractive glass shards & clean up expired splinters
        _expiredShards.Clear();
        Core.World.Query(in ShardsQuery, (Entity e, ref GlassShardComponent s, ref TransformComponent tr) =>
        {
            s.Age += dt;
            if (s.Age >= s.Lifetime)
            {
                _expiredShards.Add(e);
                return;
            }
            s.Velocity -= s.GravityUp * (9.81f * dt);
            tr.Position += (s.Velocity * dt).ToDouble();
            tr.Rotation = Quaternion.Normalize(Quaternion.CreateFromAxisAngle(s.SpinAxis, s.SpinSpeed * dt) * tr.Rotation);
            if (!e.Has<TransformDirtyComponent>()) AddComponent(e, new TransformDirtyComponent());
        });
        foreach (var e in _expiredShards)
            if (e.IsAlive()) DespawnEntity(e);
    }

    /// <summary>Public helper so combat/weapon/explosion systems can also shatter a glass window directly.</summary>
    public void ShatterWindow(Entity winEnt, Vector3 impactVelocity)
    {
        if (!winEnt.IsAlive() || !winEnt.Has<BreakableWindowComponent>()) return;
        ref var w = ref winEnt.Get<BreakableWindowComponent>();
        if (w.Broken) return;
        w.Broken = true;
        w.Health = 0f;

        if (w.StaticHandleValue >= 0)
        {
            _bepu.RemoveStatic(new StaticHandle(w.StaticHandleValue));
            w.StaticHandleValue = -1;
        }
        if (winEnt.Has<RenderMeshComponent>())
            RemoveComponent<RenderMeshComponent>(winEnt);

        if (_shardMeshId == 0 || _meshes.GetMesh(_shardMeshId) == null)
        {
            var (verts, inds) = SettlementMeshBuilder.BuildGlassShardMesh();
            _shardMeshId = _meshes.UploadDynamicMesh(verts, inds);
            _meshes.GetMesh(_shardMeshId)?.AddRef();
        }

        Vector3 up = Vector3.Normalize(Vector3.Transform(Vector3.UnitY, w.Rotation));
        Vector3 right = Vector3.Normalize(Vector3.Transform(Vector3.UnitX, w.Rotation));
        Vector3 outN = Vector3.Normalize(Vector3.Transform(Vector3.UnitZ, w.Rotation));
        Vector3 burstDir = impactVelocity.LengthSquared() > 0.5f ? Vector3.Normalize(impactVelocity) : outN;
        float baseSpeed = Math.Clamp(impactVelocity.Length() * 0.75f, 2.5f, 9.0f);
        var rng = new Random(winEnt.Id * 7919 + Environment.TickCount);

        const int shardCount = 12;
        for (int i = 0; i < shardCount; i++)
        {
            float ox = ((float)rng.NextDouble() - 0.5f) * w.Width * 0.85f;
            float oy = ((float)rng.NextDouble() - 0.5f) * w.Height * 0.85f;
            var pos = w.Center + (right * ox + up * oy).ToDouble();
            var spread = right * (((float)rng.NextDouble() - 0.5f) * 3.2f)
                       + up * ((float)rng.NextDouble() * 2.4f + 0.4f)
                       + burstDir * (baseSpeed * (0.65f + (float)rng.NextDouble() * 0.7f));
            var axis = Vector3.Normalize(new Vector3((float)rng.NextDouble() - 0.5f, (float)rng.NextDouble() - 0.5f, (float)rng.NextDouble() - 0.5f) + Vector3.UnitY * 0.1f);
            float scale = 0.65f + (float)rng.NextDouble() * 0.95f;

            var shard = SpawnEntity();
            AddComponent(shard, new TransformComponent { Position = pos, Rotation = w.Rotation, Scale = new Vector3(scale) });
            AddComponent(shard, new TransformDirtyComponent());
            AddComponent(shard, new RenderMeshComponent { MeshId = _shardMeshId });
            AddComponent(shard, new MaterialComponent { Slots = _shardMaterial });
            AddComponent(shard, new GlassShardComponent
            {
                Velocity = spread,
                SpinAxis = axis,
                SpinSpeed = 6f + (float)rng.NextDouble() * 14f,
                GravityUp = up,
                Lifetime = 3.5f + (float)rng.NextDouble() * 2.0f
            });
            _maps.Adopt(shard);
        }
    }
}
