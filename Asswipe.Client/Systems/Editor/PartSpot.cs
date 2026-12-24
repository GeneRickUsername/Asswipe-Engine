using System.Numerics;
using Asswipe.Client.Graphics.Creatures;

namespace Asswipe.Client.Systems.Editor;

/// <summary>A place for a body part on a creature, in the creature's own space.</summary>
/// <param name="Skin">Where it comes out of the skin.</param>
/// <param name="Root">Where its root is, inside.</param>
public readonly record struct PartSpot(Vector3 Skin, Vector3 Root, Quaternion Turn, string Bone)
{
    /// <summary>The same place on the other side.</summary>
    public PartSpot Flipped() => new(Skin * new Vector3(-1f, 1f, 1f), Root * new Vector3(-1f, 1f, 1f), new Quaternion(Turn.X, -Turn.Y, -Turn.Z, Turn.W), CreatureMesh.OtherSide(Bone));
}
