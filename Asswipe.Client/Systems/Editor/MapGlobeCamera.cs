using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Engine;
using Asswipe.Client.Engine.Actions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components.Graphics;
using Asswipe.Shared.Prototypes.Maps;
using Asswipe.Shared.Systems.Ground;
using Asswipe.Shared.Systems.Space;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Editor;

/// <summary>
/// The Map Editor's view over a planet, from all of it down to a doorstep. What is looked at stays on (or as high over) the ground
/// while the view goes along it, the wheel heads for what is under the mouse, and the eye is never under the ground. Yaw is a
/// compass: at 0 north is up. Over a map without planets it does nothing, and the editor's plain camera works.
/// </summary>
public sealed class MapGlobeCamera(EditorViewport view, SolarBodySystem bodies, GroundSystem grounds, RailsSystem rails, Func<MapEditorRulesPrototype> rules)
{
    /// <summary>A way of looking at the map, to come back to.</summary>
    public readonly record struct Look(Vector3D<double> Focus, float Distance, float Yaw, float Pitch);

    private const float Turning = 0.008f;
    private const int MostPast = 50;

    private readonly List<Look> _past = new();
    private (Look From, Look To, float Gone)? _flight;
    private Vector3D<double>? _held;
    private MapGlobe _globe;

    /// <summary>The view is over a planet, a moon or a star.</summary>
    public bool Over { get; private set; }
    public MapGlobe Globe => _globe;
    public bool Flying => _flight != null;
    public bool Holding => _held != null;
    public Look Now => new(view.PreciseFocus, view.Distance, view.Yaw, view.Pitch);

    /// <summary>Finds the planet under the view, and stands the view up on it. <paramref name="fallback"/> is what is up elsewhere.</summary>
    public void Sync(Func<Vector3D<double>, Quaternion> fallback)
    {
        var rule = rules();
        Over = MapGlobe.TryFind(bodies, grounds, rails, view.PreciseFocus, rule.PlanetReach, out _globe);
        if (Over && (view.PreciseFocus - _globe.Middle).Length < _globe.Radius * 0.5)
        {
            // The middle of a planet is looked at from far away only. Nearer, the same view is of the ground in front of it.
            if (view.Distance > _globe.Radius * (rule.PlanetReach + 2.0)) Over = false;
            else
            {
                view.Basis(out var forward, out _, out _);
                var way = MapGlobe.OffPole(_globe.Way(_globe.Middle - forward.ToDouble()));
                view.PreciseFocus = _globe.At(way, _globe.Radius + _globe.Top(way));
                view.Distance = (float)Math.Max(rule.NearestGround, view.Distance - _globe.Radius);
            }
        }
        view.KeepEye = Over ? OverGround : null;
        if (!Over)
        {
            (view.TopDown, _held) = (0f, null);
            view.Upright = fallback(view.Focus);
            return;
        }
        Stand();
    }

    private void Stand()
    {
        view.Upright = Single(_globe.Level(view.PreciseFocus));
        var rule = rules();
        float t = Math.Clamp((float)(view.Distance / _globe.Radius - rule.TiltFrom) / MathF.Max(0.01f, rule.TiltTo - rule.TiltFrom), 0f, 1f);
        view.TopDown = t * t * (3f - 2f * t);
    }

    private static Quaternion Single(Quaternion<double> q) => Quaternion.Normalize(new Quaternion((float)q.X, (float)q.Y, (float)q.Z, (float)q.W));

    private Vector3D<double> OverGround(Vector3D<double> eye)
    {
        var out_ = eye - _globe.Middle;
        if (out_.LengthSquared < 1.0) return eye;
        var way = _globe.Way(eye);
        double low = _globe.Radius + _globe.Land(way) + rules().EyeHeight;
        return out_.Length >= low ? eye : _globe.At(way, low);
    }

    // ------------------------------------------------------------------ the mouse and the keys

    /// <summary>Orbit, pan and wheel for this frame. <paramref name="blocked"/>: the mouse is somebody else's.</summary>
    public void Mouse(bool blocked)
    {
        if (!Over || blocked || Input.IsMouseCapturedByUi) return;
        if (InputActions.IsDownInEditor(GameAction.EditorOrbit) && Input.MouseDelta != Vector2.Zero) Orbit(Input.MouseDelta);
        if (InputActions.IsDownInEditor(GameAction.EditorPan) && Input.MouseDelta != Vector2.Zero && TryUnder(Input.MousePosition - Input.MouseDelta, out var under))
        {
            _flight = null;
            Pin(Input.MousePosition, under);
        }
        if (MathF.Abs(Input.ScrollDelta.Y) > 0.0001f) Zoom(Input.ScrollDelta.Y, Input.MousePosition);
    }

    /// <summary>Turns the view round what it looks at. From far out it is the planet that turns.</summary>
    public void Orbit(Vector2 delta)
    {
        _flight = null;
        if (view.TopDown > 0.5f)
        {
            view.Basis(out _, out var right, out var up);
            Carry((up * delta.Y - right * delta.X).ToDouble(), delta.Length() * Turning);
            return;
        }
        view.Yaw -= delta.X * Turning;
        view.Pitch = Math.Clamp(view.Pitch + delta.Y * Turning, 0.02f, 1.5f);
    }

    /// <summary>Comes nearer to what is under a pixel (or goes away from it), which stays under that pixel.</summary>
    public void Zoom(float notches, Vector2 pixel)
    {
        _flight = null;
        var rule = rules();
        float share = MathF.Exp(-notches * rule.ZoomStep), was = view.Distance;
        if (!Over || !TryUnder(pixel, out var under) || (under - Eye()).Length > was * rule.ZoomToMouse)
        {
            view.Distance = Math.Clamp(was * share, 0.3f, view.MaxDistance);
            if (Over) Stand();
            return;
        }
        view.Distance = Math.Clamp(was * share, MathF.Min(was, rule.NearestGround), view.MaxDistance);
        share = view.Distance / was;
        if (share < 1f)
        {
            // What is looked at comes down (or up) to the ground that is headed for.
            double high = (view.PreciseFocus - _globe.Middle).Length, to = (under - _globe.Middle).Length;
            view.PreciseFocus = _globe.At(_globe.Way(view.PreciseFocus), high + (to - high) * (1f - share));
        }
        Stand();
        Pin(pixel, under);
    }

    /// <summary>Goes along the ground: <paramref name="ahead"/> and <paramref name="right"/> as the view is turned, and up (m).</summary>
    public void Go(float ahead, float right, float up)
    {
        _flight = null;
        var (sin, cos) = MathF.SinCos(view.Yaw);
        var way = new Vector3D<double>(right * cos - ahead * sin, 0.0, -right * sin - ahead * cos);
        if (way.LengthSquared > 1e-12)
        {
            var to = Vector3D.Transform(way, _globe.Level(view.PreciseFocus));
            Carry(to, way.Length / (view.PreciseFocus - _globe.Middle).Length, keepCourse: true);
        }
        if (up != 0f) Lift(up);
    }

    private void Lift(double up)
    {
        var way = _globe.Way(view.PreciseFocus);
        double top = _globe.Radius + _globe.Top(way, Smallest), high = (view.PreciseFocus - _globe.Middle).Length;
        view.PreciseFocus = _globe.At(way, up > 0.0 ? high + up : Math.Max(Math.Min(high, top), high + up));
    }

    /// <summary>Hills too small to matter from here don't shake the view as it goes over them.</summary>
    private double Smallest => view.Distance * 0.25;

    /// <summary>Takes what is looked at along a great circle, as high over the ground as it was.</summary>
    private void Carry(in Vector3D<double> toward, double angle, bool keepCourse = false)
    {
        var from = Vector3D.Normalize(view.PreciseFocus - _globe.Middle);
        var axis = Vector3D.Cross(from, toward);
        if (axis.LengthSquared < 1e-18 || angle <= 0.0) return;
        var turn = Quaternion<double>.CreateFromAxisAngle(Vector3D.Normalize(axis), Math.Min(angle, 1.0));
        view.Basis(out var forward, out _, out _);
        var flat = forward.ToDouble() - from * Vector3D.Dot(forward.ToDouble(), from);
        PutFocus(Vector3D.Transform(from, turn));
        if (!keepCourse || flat.LengthSquared < 1e-9) { Stand(); return; }
        // Straight on over a ball the compass changes, not the way one goes.
        var course = Vector3D.Transform(Vector3D.Transform(flat, turn), Quaternion<double>.Conjugate(_globe.Level(view.PreciseFocus)));
        view.Yaw = MathF.Atan2((float)-course.X, (float)-course.Z);
        Stand();
    }

    /// <summary>Looks at another direction from the middle of the planet, as high over the ground as now.</summary>
    private void PutFocus(in Vector3D<double> direction)
    {
        var was = _globe.Way(view.PreciseFocus);
        double over = (view.PreciseFocus - _globe.Middle).Length - _globe.Radius - _globe.Top(was, Smallest);
        var way = MapGlobe.OffPole(_globe.Way(_globe.Middle + direction));
        view.PreciseFocus = _globe.At(way, _globe.Radius + _globe.Top(way, Smallest) + Math.Max(0.0, over));
    }

    // ------------------------------------------------------------------ the ground in the hand

    /// <summary>Takes hold of the ground under a pixel. <see cref="Drag"/> then keeps it there.</summary>
    public bool Hold(Vector2 pixel)
    {
        _held = Over && TryUnder(pixel, out var at) ? at : null;
        return _held != null;
    }

    public Vector3D<double>? Held => _held;
    public void Release() => _held = null;

    public void Drag(Vector2 pixel)
    {
        if (!Over || _held is not { } at) return;
        _flight = null;
        Pin(pixel, at);
    }

    /// <summary>The ground or water under a pixel, with the view as it is set now.</summary>
    public bool TryUnder(Vector2 pixel, out Vector3D<double> at)
    {
        at = default;
        return Over && Ray(pixel, out var eye, out var way) && _globe.TryRay(eye, way, out at);
    }

    /// <summary>Turns the planet under the view until a point of it is under a pixel.</summary>
    private void Pin(Vector2 pixel, in Vector3D<double> point)
    {
        var want = Vector3D.Normalize(point - _globe.Middle);
        double high = (point - _globe.Middle).Length;
        for (int i = 0; i < 6; i++)
        {
            if (!Ray(pixel, out var eye, out var way) || !MapGlobe.Sphere(eye - _globe.Middle, Vector3D.Normalize(way.ToDouble()), high, out double far)) return;
            var has = Vector3D.Normalize(eye + Vector3D.Normalize(way.ToDouble()) * far - _globe.Middle);
            var axis = Vector3D.Cross(has, want);
            double sin = axis.Length, angle = Math.Atan2(sin, Vector3D.Dot(has, want));
            if (angle * high < view.Distance * 1e-7 || sin < 1e-15) return;
            // A step near the horizon reaches far round the planet; it is taken bit by bit.
            angle = Math.Min(angle, Math.Min(0.3, view.Distance / high));
            PutFocus(Vector3D.Transform(Vector3D.Normalize(view.PreciseFocus - _globe.Middle), Quaternion<double>.CreateFromAxisAngle(axis / sin, angle)));
            Stand();
        }
    }

    private Vector3D<double> Eye()
    {
        view.Pose(out var eye, out _, out _, out _);
        return eye;
    }

    private bool Ray(Vector2 pixel, out Vector3D<double> eye, out Vector3 way)
    {
        view.Pose(out eye, out var forward, out var right, out var up);
        way = forward;
        var size = Input.FramebufferSize;
        if (size.X <= 0 || size.Y <= 0) return false;
        float half = HalfView();
        way = Vector3.Normalize(forward + right * ((2f * pixel.X / size.X - 1f) * half * size.X / size.Y) - up * ((2f * pixel.Y / size.Y - 1f) * half));
        return true;
    }

    private float HalfView() => MathF.Tan((view.Camera.IsAlive() ? view.Camera.Get<CameraComponent>().FieldOfView : 45f) * MathF.PI / 360f);

    /// <summary>From how far a pixel is so many metres.</summary>
    public double DistanceFor(double metresAPixel) => metresAPixel * Math.Max(1, Input.FramebufferSize.Y) / (2.0 * HalfView());

    /// <summary>How many metres a pixel is where the view looks.</summary>
    public double MetresAPixel => 2.0 * view.Distance * HalfView() / Math.Max(1, Input.FramebufferSize.Y);

    // ------------------------------------------------------------------ flying to places, and back

    /// <summary>Remembers this view, to come back to.</summary>
    public void Remember()
    {
        if (_past.Count > 0 && _past[^1] == Now) return;
        _past.Add(Now);
        if (_past.Count > MostPast) _past.RemoveAt(0);
    }

    public void Forget()
    {
        (_flight, _held) = (null, null);
        _past.Clear();
    }

    /// <summary>Goes to another view: along the ground when it is over the same planet, else at once.</summary>
    public void FlyTo(Look to, bool remember = true, bool atOnce = false)
    {
        if (remember) Remember();
        to = to with { Distance = Math.Clamp(to.Distance, 0.3f, view.MaxDistance) };
        _held = null;
        bool near = Over && (to.Focus - _globe.Middle).Length is var high && high > _globe.Radius * 0.5 && high < _globe.Radius * rules().PlanetReach;
        if (near && !atOnce && rules().FlightSeconds > 0f) { _flight = (Now, to, 0f); return; }
        _flight = null;
        Put(to);
    }

    /// <summary>Flies to where a point is under a pixel, looked at from so far (m).</summary>
    public void FlyUnder(Vector2 pixel, in Vector3D<double> at, float distance)
    {
        var was = Now;
        Put(was with { Focus = at, Distance = distance, Pitch = rules().FlightPitch });
        Stand();
        Pin(pixel, at);
        var to = Now;
        Put(was);
        Stand();
        FlyTo(to);
    }

    /// <summary>The view before the last jump. False when there is none.</summary>
    public bool Back()
    {
        if (_past.Count == 0) return false;
        var to = _past[^1];
        _past.RemoveAt(_past.Count - 1);
        FlyTo(to, remember: false);
        return true;
    }

    /// <summary>Turns north up.</summary>
    public void North()
    {
        if (!Over) { view.Yaw = 0f; return; }
        FlyTo(Now with { Yaw = 0f }, remember: false);
    }

    private void Put(Look to) => (view.PreciseFocus, view.Distance, view.Yaw, view.Pitch) = (to.Focus, to.Distance, to.Yaw, to.Pitch);

    public void Update(float deltaTime)
    {
        if (_flight is not { } flight) return;
        if (!Over) { _flight = null; Put(flight.To); return; }
        flight.Gone += deltaTime / MathF.Max(0.01f, rules().FlightSeconds);
        if (flight.Gone >= 1f) { _flight = null; Put(flight.To); Stand(); return; }
        _flight = flight;
        float t = flight.Gone * flight.Gone * (3f - 2f * flight.Gone);
        var (from, to) = (flight.From, flight.To);
        Vector3D<double> a = from.Focus - _globe.Middle, b = to.Focus - _globe.Middle;
        double aLen = a.Length, bLen = b.Length;
        double high = aLen + (bLen - aLen) * t;
        var way = aLen > 1e-9 ? a / aLen : Vector3D<double>.UnitY;
        var bWay = bLen > 1e-9 ? b / bLen : way;
        var axis = Vector3D.Cross(way, bWay);
        double angle = Math.Atan2(axis.Length, Vector3D.Dot(way, bWay));
        if (angle > 1e-9)
        {
            Vector3D<double> unitAxis;
            if (axis.LengthSquared > 1e-18) unitAxis = Vector3D.Normalize(axis);
            else
            {
                // Exact antipodal flight (angle ~= pi): pick any orthogonal meridian axis instead of snapping at t = 1.
                var fallback = Math.Abs(way.Y) < 0.9 ? Vector3D<double>.UnitY : Vector3D<double>.UnitX;
                unitAxis = Vector3D.Normalize(Vector3D.Cross(way, fallback));
            }
            way = Vector3D.Transform(way, Quaternion<double>.CreateFromAxisAngle(unitAxis, angle * t));
        }
        view.PreciseFocus = _globe.Middle + way * high;
        // A long way is flown higher up, so that one sees where it goes.
        float hump = (float)Math.Max(0.0, angle * high - Math.Max(from.Distance, to.Distance)) * 2f * t * (1f - t);
        view.Distance = MathF.Exp(float.Lerp(MathF.Log(MathF.Max(1e-3f, from.Distance)), MathF.Log(MathF.Max(1e-3f, to.Distance)), t)) + hump;
        view.Yaw = from.Yaw + (float)Math.IEEERemainder(to.Yaw - from.Yaw, Math.Tau) * t;
        view.Pitch = float.Lerp(from.Pitch, to.Pitch, t);
        Stand();
    }

    /// <summary>A view of all of a planet, from the side it is seen from now.</summary>
    public Look? Whole(string id)
    {
        if (!MapGlobe.TryGet(bodies, grounds, id, out var globe)) return null;
        var toward = (Over && _globe.Id == id ? view.PreciseFocus : Eye()) - globe.Middle;
        var way = MapGlobe.OffPole(globe.Way(globe.Middle + (toward.LengthSquared > 1.0 ? toward : Vector3D<double>.UnitY)));
        return new Look(globe.At(way, globe.Radius + globe.Top(way)), (float)(globe.Radius * rules().PlanetFrom), 0f, view.Pitch);
    }

    /// <summary>A view of a latitude and longitude of a planet.</summary>
    public Look? Place(string id, double latitude, double longitude, float distance)
    {
        if (!MapGlobe.TryGet(bodies, grounds, id, out var globe)) return null;
        var way = MapGlobe.OffPole(Asswipe.Shared.Maps.SettlementPlacement.Direction(latitude, longitude));
        return new Look(globe.At(way, globe.Radius + globe.Top(way)), distance, view.Yaw, rules().FlightPitch);
    }
}
