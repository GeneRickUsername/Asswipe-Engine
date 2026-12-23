using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Bones;
using Asswipe.Shared.Components.Maps;
using Asswipe.Shared.Components.Mesh;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Systems.Space;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems;

/// <summary>Has bounced light traced again round things that move, come or go, since they stand in its way and throw some back.</summary>
public sealed class MovingLightBlockSystem : EntitySystem
{
    [Dependency] private BounceLightSystem _light = default!;
    [Dependency] private SpaceSystem _spaces = default!;

    /// <summary>Something that moves (m) or turns (of a unit vector) less than this since light was last traced round it stands still.</summary>
    private const double Moved = 0.05, Turned = 0.05;

    private struct Known
    {
        public Vector3D<double> At, Along, Up;
        public int Space, Look;
    }

    private static readonly QueryDescription Meshes = new QueryDescription().WithAll<RenderMeshComponent, TransformComponent>();

    private readonly Dictionary<Entity, Known> _known = new();
    private readonly List<Entity> _gone = [];
    private int _look;

    public override ExecutionPhase Phase => ExecutionPhase.Render;
    /// <summary>Right after BounceLightSystem.</summary>
    public override int Order => -4;

    public override void Update(float deltaTime)
    {
        _look++;
        int seen = 0;
        float reach = _light.Pass.Rules.MoverReach;
        Core.World.Query(in Meshes, (Entity e, ref RenderMeshComponent _, ref TransformComponent t) =>
        {
            seen++;
            var world = t.WorldMatrix;
            var (at, along, up) = (world.GetTranslation(), new Vector3D<double>(world.M11, world.M12, world.M13), new Vector3D<double>(world.M21, world.M22, world.M23));
            ref var known = ref System.Runtime.InteropServices.CollectionsMarshal.GetValueRefOrAddDefault(_known, e, out bool before);
            known.Look = _look;
            bool body = e.Has<SkinnedMeshComponent>();
            if (before && !body && (at - known.At).LengthSquared < Moved * Moved && (along - known.Along).LengthSquared < Turned * Turned && (up - known.Up).LengthSquared < Turned * Turned) return;
            // Where it was is free now.
            if (before && (at - known.At).LengthSquared > reach * reach) _light.Disturb(known.Space, known.At.ToFloat(), reach, gradual: true);
            (known.At, known.Along, known.Up, known.Space) = (at, along, up, _spaces.SlotOf(e));
            // Walls of a map only come and go; that they come is told by nobody else.
            _light.Disturb(known.Space, at.ToFloat(), before || !e.Has<MapBrushComponent>() ? reach : e.Get<MapBrushComponent>().Size.Length() * 0.5f + _light.Pass.Rules.WallReach, gradual: before);
        });
        if (_known.Count == seen) return;
        _gone.Clear();
        foreach (var (e, known) in _known)
        {
            if (known.Look == _look) continue;
            _gone.Add(e);
            _light.Disturb(known.Space, known.At.ToFloat(), reach, gradual: false);
        }
        foreach (var e in _gone) _known.Remove(e);
    }
}
