using System.Numerics;
using Asswipe.Engine.Extensions;
using Silk.NET.Maths;
using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Client.Audio.Acoustics;
using Asswipe.Shared.Components.Audio;
using Asswipe.Shared.Components.Graphics;
using Asswipe.Shared.Components.Maps;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Audio;
using Asswipe.Shared.Systems.Ground;
using Asswipe.Shared.YAML;

namespace Asswipe.Client.Systems.Audio;

/// <summary>
/// The world as sound rays see it: the same static geometry characters walk on, with each surface's acoustic material. That is
/// the entity's AcousticSurface, else what it looks like it is made of, else what its map tag usually is, else the ground.
///
/// Rays come from several threads at once (<see cref="RayWorkers"/>), while the main one waits: everything here only reads.
/// </summary>
public sealed class AcousticSurfaceSystem : EntitySystem, IAcousticScene
{
    /// <summary>Stands in for a material id with no prototype.</summary>
    private static readonly AcousticMaterialPrototype Fallback = new();

    [Dependency] private GroundSystem _ground = default!;

    private AcousticsPrototype? _settings;
    /// <summary>The default acoustics, or the built-in numbers when the file is missing.</summary>
    public AcousticsPrototype Settings => _settings ??= Proto.TryIndex<AcousticsPrototype>(AcousticsPrototype.DefaultId) ?? new AcousticsPrototype();

    /// <summary>Rays traced since the start (console).</summary>
    public long RaysTraced => Interlocked.Read(ref _raysTraced);
    private long _raysTraced;

    public override void RegisterSystem()
    {
        // What is set up on first use is set up here, on one thread, before rays on several can ask for it.
        _ = Settings;
        _ = Component<AcousticSurfaceComponent>.ComponentType;
        _ = Component<MaterialComponent>.ComponentType;
        _ = Component<MapBrushComponent>.ComponentType;
    }

    /// <summary>What the rays are measured from; <see cref="SoundSystem"/> keeps it near the listener.</summary>
    public Vector3D<double> Origin { get; internal set; }

    public bool Trace(Vector3 origin, Vector3 direction, float maxDistance, out AcousticHit hit) =>
        Trace(Origin + origin.ToDouble(), direction, maxDistance, out hit);

    /// <summary>The same from a place in the world.</summary>
    public bool Trace(in Vector3D<double> origin, Vector3 direction, float maxDistance, out AcousticHit hit)
    {
        Interlocked.Increment(ref _raysTraced);
        hit = default;
        if (!Core.WorldQuery.RaycastWorld(origin, direction, maxDistance, out var world)) return false;
        hit = new AcousticHit
        {
            Distance = world.Distance,
            Normal = world.Normal,
            Material = MaterialOf(world.Surface),
            Surface = world.Surface == Entity.Null ? -1 : world.Surface.Id,
        };
        return true;
    }

    /// <summary>What is underfoot or under a wheel. On a planet it knows gravel from grass, which rays don't: too many of them ask.</summary>
    /// <param name="bare">Nobody's: the ground itself.</param>
    /// <param name="otherwise">What it is when it isn't the ground.</param>
    public AcousticMaterialPrototype Underfoot(bool bare, in Vector3D<double> at, Vector3 normal, AcousticMaterialPrototype otherwise) =>
        bare && _ground.CoverAt(at, normal) is { } cover && Settings.GroundSurfaces.TryGetValue(cover, out var id) && Proto.TryIndex<AcousticMaterialPrototype>(id.Id ?? string.Empty) is { } known ? known : otherwise;

    public AcousticMaterialPrototype MaterialOf(Entity surface) => MaterialOf(surface, Settings.DefaultSurface);

    /// <param name="otherwise">What it is made of when nothing about it says so.</param>
    public AcousticMaterialPrototype MaterialOf(Entity surface, ProtoId<AcousticMaterialPrototype> otherwise)
    {
        ProtoId<AcousticMaterialPrototype> id = default;
        if (SkeletonHierarchy.IsAlive(surface))
        {
            if (surface.Has<AcousticSurfaceComponent>()) id = surface.Get<AcousticSurfaceComponent>().Material;
            if (!id.IsValid && surface.Has<MaterialComponent>() && surface.Get<MaterialComponent>().Slots is { Count: > 0 } slots)
                Settings.MaterialSurfaces.TryGetValue(slots[0].Type, out id);
            if (!id.IsValid && surface.Has<MapBrushComponent>())
                Settings.BrushSurfaces.TryGetValue(surface.Get<MapBrushComponent>().Tag, out id);
        }
        if (!id.IsValid) id = otherwise;
        return Proto.TryIndex<AcousticMaterialPrototype>(id.Id ?? string.Empty) ?? Fallback;
    }
}
