using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Maps;
using Asswipe.Shared.Maps;

namespace Asswipe.Shared.Physics;

/// <summary>
/// Ray against characters (not level geometry): distance to the nearest character along the ray, skipping
/// <paramref name="ignore"/>. The client answers with DamageSystem's bone colliders, the server with FirearmSystem's capsules.
/// </summary>
public delegate bool CharacterRaycast(Vector3 origin, Vector3 direction, float maxDistance, Entity ignore, out float distance);


