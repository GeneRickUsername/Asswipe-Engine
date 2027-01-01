using System.Numerics;
using Asswipe.Client.Engine;
using Asswipe.Shared.Prototypes.Maps;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Editor;

/// <summary>
/// Two clicks to put something on a planet. From far away a pixel is many metres, so the first click only flies down to the spot,
/// which ends up under the mouse. Until the mouse moves it is that very spot, and the next click uses it.
/// </summary>
public sealed class MapPlaceAim(MapGlobeCamera camera, Func<MapEditorRulesPrototype> rules)
{
    private (Vector3D<double> At, Vector2 Mouse)? _spot;

    /// <summary>A click here would be a guess.</summary>
    public bool Far => camera.Over && camera.MetresAPixel > rules().PlacePixel;

    public void Forget() => _spot = null;

    public bool TryAt(Vector2 mouse, out Vector3D<double> at)
    {
        if (_spot is { } spot)
        {
            at = spot.At;
            if (camera.Flying || Vector2.Distance(mouse, spot.Mouse) <= rules().DragFrom) return true;
            _spot = null;
        }
        return camera.TryUnder(mouse, out at);
    }

    /// <summary>Takes a click from far away and flies down. False when the view is near enough to place.</summary>
    public bool Dive(Vector2 mouse)
    {
        if (camera.Flying) return true;
        if (!Far || !camera.TryUnder(mouse, out var at)) return false;
        _spot = (at, mouse);
        camera.FlyUnder(mouse, at, (float)Math.Min(rules().PlaceView, camera.DistanceFor(rules().PlacePixel * 0.5)));
        return true;
    }
}
