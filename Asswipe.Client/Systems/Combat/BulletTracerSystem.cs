using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.Maps;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Mesh;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Network;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Combat;

/// <summary>Visual stretched tracer / supersonic vapor / underwater cavitation streak following a projectile.</summary>
[NotReplicated]
public struct BulletTracerComponent : IComponent
{
    public Vector3D<double> Start;
    public Vector3D<double> End;
    public float Thickness;
    public float LifeLeft;
    public float MaxLife;
    public bool Detaching;
}

/// <summary>
/// Orients and stretches instanced <see cref="BulletTracerComponent"/> meshes between their previous and current
/// positions, fading out smoothly after projectile impact or stop.
/// </summary>
public sealed class BulletTracerSystem : EntitySystem
{
    [Dependency] private MapBrushSystem _brushes = default!;

    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -58; // right after FirearmEffectsSystem (-60)

    private static readonly QueryDescription Tracers = new QueryDescription().WithAll<BulletTracerComponent, TransformComponent>();
    private readonly List<Entity> _list = new();

    public Entity SpawnTracer(in Vector3D<double> start, in Vector3D<double> end, Vector4 color, float thickness, float fadeSeconds = 0.07f)
    {
        uint meshId = _brushes.CubeMesh(color);
        if (meshId == 0) return Entity.Null;
        var e = Core.World.Create(
            new TransformComponent { Position = start, Rotation = Quaternion.Identity, Scale = new Vector3(thickness, thickness, 0.1f) },
            new RenderMeshComponent { MeshId = meshId },
            new BulletTracerComponent { Start = start, End = end, Thickness = thickness, LifeLeft = fadeSeconds, MaxLife = fadeSeconds }
        );
        Align(e, ref e.Get<BulletTracerComponent>(), ref e.Get<TransformComponent>());
        return e;
    }

    public override void Update(float deltaTime)
    {
        float dt = Math.Clamp(deltaTime, 0f, 0.1f);
        _list.Clear();
        Core.World.Query(in Tracers, (Entity e) => _list.Add(e));
        foreach (var e in _list)
        {
            if (!SkeletonHierarchy.IsAlive(e)) continue;
            ref var tr = ref e.Get<BulletTracerComponent>();
            if (tr.Detaching)
            {
                tr.LifeLeft -= dt;
                if (tr.LifeLeft <= 0f) { DespawnEntity(e); continue; }
            }
            ref var t = ref e.Get<TransformComponent>();
            Align(e, ref tr, ref t);
        }
    }

    private static void Align(Entity e, ref BulletTracerComponent tr, ref TransformComponent t)
    {
        Vector3 delta = (tr.End - tr.Start).ToFloat();
        float len = delta.Length();
        if (len < 1e-4f)
        {
            t.Scale = Vector3.Zero;
            t.WorldMatrix = t.LocalMatrix;
            return;
        }
        Vector3 dir = delta / len;
        // Clamp visual streak length so ultra-fast rounds look like crisp tracers rather than 20m beams.
        float visLen = Math.Clamp(len, 0.18f, 3.2f);
        Vector3D<double> tail = tr.End - (dir * visLen).ToDouble();
        float fade = tr.Detaching && tr.MaxLife > 1e-4f ? Math.Clamp(tr.LifeLeft / tr.MaxLife, 0f, 1f) : 1f;
        float thick = tr.Thickness * (0.35f + 0.65f * fade);

        t.Position = tail + (dir * (visLen * 0.5f)).ToDouble();
        t.Rotation = LookZ(dir);
        t.Scale = new Vector3(thick, thick, visLen);
        t.WorldMatrix = t.LocalMatrix;
    }

    private static Quaternion LookZ(Vector3 forward)
    {
        Vector3 up = MathF.Abs(forward.Y) < 0.95f ? Vector3.UnitY : Vector3.UnitX;
        Vector3 right = Vector3.Normalize(Vector3.Cross(up, forward));
        Vector3 realUp = Vector3.Cross(forward, right);
        var m = new Matrix4x4(
            right.X, right.Y, right.Z, 0f,
            realUp.X, realUp.Y, realUp.Z, 0f,
            forward.X, forward.Y, forward.Z, 0f,
            0f, 0f, 0f, 1f);
        return Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(m));
    }
}
