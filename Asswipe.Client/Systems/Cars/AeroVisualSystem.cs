using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.Maps;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Cars;
using Asswipe.Shared.Components.Mesh;
using Asswipe.Shared.Engine;

namespace Asswipe.Client.Systems.Cars;

/// <summary>
/// Automatically provides shaded 3D wing, tail, and engine nacelle meshes for procedural
/// <see cref="AeroSurfaceComponent"/> and <see cref="AeroPropulsorComponent"/> entities that do not have a static GLB.
/// </summary>
public sealed class AeroVisualSystem : EntitySystem
{
    [Dependency] private MapBrushSystem _brushes = default!;

    private static readonly QueryDescription Wings = new QueryDescription().WithAll<AeroSurfaceComponent, TransformComponent>().WithNone<LoadMeshComponent, RenderMeshComponent>();
    private static readonly QueryDescription Engines = new QueryDescription().WithAll<AeroPropulsorComponent, TransformComponent>().WithNone<LoadMeshComponent, RenderMeshComponent>();

    private readonly List<Entity> _scratch = new();

    public override ExecutionPhase Phase => ExecutionPhase.PostPhysics;
    public override int Order => 42;

    public override void Update(float deltaTime)
    {
        _scratch.Clear();
        Core.World.Query(in Wings, (Entity e) => _scratch.Add(e));
        for (int i = 0; i < _scratch.Count; i++)
        {
            Entity e = _scratch[i];
            var wing = e.Get<AeroSurfaceComponent>();
            Vector4 col = wing.ControlRole switch
            {
                AeroControlRole.Elevator => new(0.62f, 0.66f, 0.70f, 1f),
                AeroControlRole.Rudder   => new(0.56f, 0.60f, 0.66f, 1f),
                _                        => new(0.68f, 0.72f, 0.76f, 1f)
            };
            uint mesh = _brushes.CubeMesh(col);
            if (mesh != 0)
            {
                AddComponent(e, new RenderMeshComponent { MeshId = mesh });
                ref var t = ref e.Get<TransformComponent>();
                t.Scale = wing.VisualSize;
                t.WorldMatrix = t.LocalMatrix;
            }
        }

        _scratch.Clear();
        Core.World.Query(in Engines, (Entity e) => _scratch.Add(e));
        for (int i = 0; i < _scratch.Count; i++)
        {
            Entity e = _scratch[i];
            uint mesh = _brushes.CubeMesh(new Vector4(0.22f, 0.25f, 0.28f, 1f));
            if (mesh != 0)
            {
                AddComponent(e, new RenderMeshComponent { MeshId = mesh });
                ref var t = ref e.Get<TransformComponent>();
                t.Scale = new Vector3(0.62f, 0.62f, 0.92f);
                t.WorldMatrix = t.LocalMatrix;
            }
        }
    }
}
