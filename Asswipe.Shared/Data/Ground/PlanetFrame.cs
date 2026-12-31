using System.Numerics;
using Asswipe.Engine.Extensions;
using Silk.NET.Maths;

namespace Asswipe.Shared.Data.Ground;

/// <summary>Where a planet is and how it is turned. A space on its ground has the planet turned so that up there is +Y.</summary>
public readonly struct PlanetFrame
{
    public readonly Vector3D<double> Middle;
    public readonly Quaternion<double> Turn;

    public PlanetFrame(in Vector3D<double> middle, Quaternion turn)
    {
        Middle = middle;
        var wide = new Quaternion<double>(turn.X, turn.Y, turn.Z, turn.W);
        Turn = wide.LengthSquared() < 1e-9 ? Quaternion<double>.Identity : Quaternion<double>.Normalize(wide);
    }

    /// <summary>A place, from the planet's middle along its own axes.</summary>
    public Vector3D<double> In(in Vector3D<double> at) => InWay(at - Middle);
    public Vector3D<double> InWay(in Vector3D<double> way) => Vector3D.Transform(way, Quaternion<double>.Conjugate(Turn));
    public Vector3D<double> Out(in Vector3D<double> at) => Middle + OutWay(at);
    public Vector3D<double> OutWay(in Vector3D<double> way) => Vector3D.Transform(way, Turn);

    public Quaternion TurnFloat => new((float)Turn.X, (float)Turn.Y, (float)Turn.Z, (float)Turn.W);
}
