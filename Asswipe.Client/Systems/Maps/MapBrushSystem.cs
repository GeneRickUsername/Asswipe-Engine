using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Graphics.Buffers;
using Asswipe.Client.Managers;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Maps;
using Asswipe.Shared.Components.Mesh;
using Asswipe.Shared.Engine;
using Asswipe.Systems.Physics;
using BepuPhysics;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Maps;

/// <summary>Client-side build state of a <see cref="MapBrushComponent"/> (what was last turned into a mesh and a static).</summary>
public struct MapBrushBuiltComponent : IComponent
{
    public StaticHandle Static;
    public bool HasStatic;
    public Vector3 Size;
    public Vector3D<double> Position;
    public Quaternion Rotation;
    public Vector4 Color;
    public bool Collide;
    public bool Visible;
}

/// <summary>
/// Turns map boxes into something you can see and stand on: a unit cube mesh (one per colour, vertex-coloured, scaled by
/// the Transform) and a rotated Bepu static box, so CombatMovementSystem's ground and wall probes hit them.
/// Rebuilds when a brush moves, resizes or changes colour (Map Editor), and removes the static when the brush goes away.
/// Runs at PrePhysics before movement and rendering.
/// </summary>
public sealed class MapBrushSystem : EntitySystem
{
    [Dependency] private VulkanMeshManager _meshes = default!;
    [Dependency] private BepuPhysicsSystem _bepu = default!;

    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;
    public override int Order => -140;

    private static readonly QueryDescription Brushes = new QueryDescription().WithAll<MapBrushComponent, TransformComponent>();

    private readonly Dictionary<uint, uint> _cubeByColor = new();
    private readonly Dictionary<Entity, StaticHandle> _statics = new();
    private readonly List<Entity> _scratch = new();

    public int StaticCount => _statics.Count;

    public override void Update(float deltaTime)
    {
        _scratch.Clear();
        Core.World.Query(in Brushes, (Entity e) => _scratch.Add(e));
        foreach (var e in _scratch)
        {
            if (!e.IsAlive()) continue;
            var brush = e.Get<MapBrushComponent>();
            var t = e.Get<TransformComponent>();
            bool built = e.Has<MapBrushBuiltComponent>();
            var b = built ? e.Get<MapBrushBuiltComponent>() : default;
            if (built && b.Size == brush.Size && b.Position == t.Position && b.Rotation == t.Rotation && b.Color == brush.Color
                && b.Collide == brush.Collide && b.Visible == brush.Visible)
                continue;
            Build(e, brush, t, b, built);
        }

        // Brushes whose component was removed (or entity despawned without the event reaching us).
        if (_statics.Count > _scratch.Count)
        {
            foreach (var e in _statics.Keys.ToList())
                if (!e.IsAlive() || !e.Has<MapBrushComponent>()) DropStatic(e);
        }
    }

    private void Build(Entity e, MapBrushComponent brush, TransformComponent t, MapBrushBuiltComponent old, bool built)
    {
        if (built && old.HasStatic) DropStatic(e);

        var b = new MapBrushBuiltComponent
        {
            Size = brush.Size, Position = t.Position, Rotation = t.Rotation, Color = brush.Color, Collide = brush.Collide, Visible = brush.Visible
        };

        if (brush.Collide)
        {
            b.Static = _bepu.AddStaticBox(t.Position.ToFloat(), t.Rotation, Vector3.Max(brush.Size, new Vector3(0.01f)));
            b.HasStatic = true;
            _statics[e] = b.Static;
        }

        ref var tr = ref e.Get<TransformComponent>();
        tr.Scale = brush.Size;
        if (!e.Has<TransformDirtyComponent>()) AddComponent(e, new TransformDirtyComponent());

        if (brush.Visible)
        {
            uint mesh = CubeMesh(brush.Color);
            if (mesh != 0)
            {
                if (e.Has<RenderMeshComponent>()) e.Get<RenderMeshComponent>().MeshId = mesh;
                else AddComponent(e, new RenderMeshComponent { MeshId = mesh });
            }
        }
        else if (e.Has<RenderMeshComponent>()) RemoveComponent<RenderMeshComponent>(e);

        if (built) e.Get<MapBrushBuiltComponent>() = b;
        else AddComponent(e, b);
    }

    private void DropStatic(Entity e)
    {
        if (!_statics.Remove(e, out var handle)) return;
        _bepu.RemoveStatic(handle);
        if (e.IsAlive() && e.Has<MapBrushBuiltComponent>()) e.Get<MapBrushBuiltComponent>().HasStatic = false;
    }

    [Event]
    public void OnBrushDeleted(ref EntityBeforeDeletedEvent ev)
    {
        if (_statics.ContainsKey(ev.Entity)) DropStatic(ev.Entity);
    }

    // =========================================================================================================
    // Cube mesh
    // =========================================================================================================

    /// <summary>A unit cube in one vertex colour, cached (map brushes, weapon parts).</summary>
    public uint CubeMesh(Vector4 color)
    {
        uint key = Pack(color);
        if (_cubeByColor.TryGetValue(key, out uint id) && _meshes.GetMesh(id) != null) return id;
        var (vertices, indices) = BuildCube(color);
        id = _meshes.UploadDynamicMesh(vertices, indices);
        _meshes.GetMesh(id)?.AddRef(); // owned by this cache, never released by entity cleanup
        _cubeByColor[key] = id;
        return id;
    }

    private static uint Pack(Vector4 c)
    {
        static uint B(float v) => (uint)Math.Clamp((int)MathF.Round(v * 255f), 0, 255);
        return B(c.X) | B(c.Y) << 8 | B(c.Z) << 16 | B(c.W) << 24;
    }

    /// <summary>Unit cube centred on the origin, 24 vertices (flat normals per face), counter-clockwise outward faces.</summary>
    public static (Vertex[] Vertices, uint[] Indices) BuildCube(Vector4 color)
    {
        var verts = new List<Vertex>(24);
        var idx = new List<uint>(36);
        Vector3[] normals = { Vector3.UnitX, -Vector3.UnitX, Vector3.UnitY, -Vector3.UnitY, Vector3.UnitZ, -Vector3.UnitZ };
        foreach (var n in normals)
        {
            Vector3 u = MathF.Abs(n.Y) > 0.5f ? Vector3.UnitX : Vector3.UnitY;
            Vector3 v = Vector3.Cross(n, u);
            u = Vector3.Cross(v, n);
            uint start = (uint)verts.Count;
            Vector3 c = n * 0.5f;
            Vector3[] corners = { c - u * 0.5f - v * 0.5f, c + u * 0.5f - v * 0.5f, c + u * 0.5f + v * 0.5f, c - u * 0.5f + v * 0.5f };
            Vector2[] uvs = { new(0, 0), new(1, 0), new(1, 1), new(0, 1) };
            for (int i = 0; i < 4; i++)
                verts.Add(new Vertex { Position = corners[i], Normal = n, UV = uvs[i], Color = color });
            // (u x v) == n, so 0-1-2 is counter-clockwise seen from outside.
            idx.AddRange(new[] { start, start + 1, start + 2, start, start + 2, start + 3 });
        }
        return (verts.ToArray(), idx.ToArray());
    }
}
