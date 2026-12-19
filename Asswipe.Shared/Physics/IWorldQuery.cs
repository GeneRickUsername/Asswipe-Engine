using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Maps;
using Asswipe.Shared.Maps;

namespace Asswipe.Shared.Physics;

/// <summary>
/// Ray queries against static level geometry, shared by character movement, the aim rig and weapons so the same code runs
/// on the client (Bepu statics: terrain chunks, map boxes) and on the dedicated server (no Bepu: map boxes analytically).
/// <see cref="Core.WorldQuery"/> holds the active provider.
/// </summary>
public interface IWorldQuery
{
    bool RaycastWorld(Vector3 origin, Vector3 direction, float maxDistance, out WorldHit hit);
}

