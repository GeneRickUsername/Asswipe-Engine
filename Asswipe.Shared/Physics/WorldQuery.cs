using System.Numerics;

namespace Asswipe.Shared.Physics;

/// <summary>
/// Ray against characters (not level geometry): distance to the nearest character along the ray, skipping
/// <paramref name="ignore"/>. The client answers with DamageSystem's bone colliders, the server with FirearmSystem's capsules.
/// </summary>
public delegate bool CharacterRaycast(Silk.NET.Maths.Vector3D<double> origin, Vector3 direction, float maxDistance, Entity ignore, out float distance);


