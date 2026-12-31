using System.Numerics;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Space;
using Asswipe.Shared.Prototypes.Maps;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Spawning;

/// <summary>A place to put something.</summary>
/// <param name="Turn">Upright there: from +Y to away from the ground.</param>
public readonly record struct SpawnSpot(Vector3D<double> At, Quaternion Turn)
{
    public Vector3 Up => Vector3.Transform(Vector3.UnitY, Turn);

    /// <summary>The same place, for a part whose middle is over the ground and that leans.</summary>
    public SpawnSpot For(SpawnPartPrototype part, Quaternion leans) => new(At + (Up * part.Lift).ToDouble(), Quaternion.Normalize(Turn * leans));
}

/// <summary>Where the spawn menu puts what was picked: into the running game, or into the map that is being edited.</summary>
public interface ISpawnTarget
{
    /// <summary>The height things land on where the mouse is over nothing.</summary>
    double Floor { get; }

    bool Put(string prototype, in SpawnSpot spot, out string said);
    bool Put(SpawnPartPrototype part, in SpawnSpot spot, out string said);

    /// <summary>Stamps a level. <paramref name="replaced"/> is the stamp it takes the place of, or <see cref="Entity.Null"/>.</summary>
    bool Stamp(in LevelStampComponent what, in TransformComponent at, Entity replaced, out string said);
    bool Remove(Entity stamp, out string said);
    bool Go(Entity stamp, out string said);
}

