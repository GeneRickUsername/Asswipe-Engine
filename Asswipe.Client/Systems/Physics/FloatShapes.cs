using System.Numerics;
using Asswipe.Shared.Data.Ocean;
using BepuPhysics;
using BepuPhysics.Collidables;

namespace Asswipe.Systems.Physics;

/// <summary>Cuts the shapes of bodies into parts that float each for itself, so that things turn and lie as they do in water.</summary>
public static class FloatShapes
{
    /// <summary>A long round shape has this many parts.</summary>
    private const int Slices = 4;

    /// <param name="up">The way that is up, one long.</param>
    public static void Cut(Shapes shapes, TypedIndex shape, Vector3 at, Quaternion turn, Vector3 up, List<FloatPart> parts)
    {
        if (!shape.Exists) return;
        switch (shape.Type)
        {
            case Sphere.Id:
            {
                float r = shapes.GetShape<Sphere>(shape.Index).Radius;
                parts.Add(new FloatPart(at, 4f / 3f * MathF.PI * r * r * r, r));
                break;
            }
            case Capsule.Id:
            {
                var s = shapes.GetShape<Capsule>(shape.Index);
                Round(at, turn, up, s.Radius, s.HalfLength + s.Radius, MathF.PI * s.Radius * s.Radius * (2f * s.HalfLength + 4f / 3f * s.Radius), parts);
                break;
            }
            case Cylinder.Id:
            {
                var s = shapes.GetShape<Cylinder>(shape.Index);
                if (s.HalfLength > s.Radius) Round(at, turn, up, s.Radius, s.HalfLength, MathF.PI * s.Radius * s.Radius * 2f * s.HalfLength, parts);
                // As wide as a box with the same top.
                else Box(at, turn, up, new Vector3(s.Radius * 0.886f, s.HalfLength, s.Radius * 0.886f), parts);
                break;
            }
            case BepuPhysics.Collidables.Box.Id:
            {
                var s = shapes.GetShape<Box>(shape.Index);
                Box(at, turn, up, new Vector3(s.HalfWidth, s.HalfHeight, s.HalfLength), parts);
                break;
            }
            case Compound.Id:
            {
                ref var s = ref shapes.GetShape<Compound>(shape.Index);
                for (int i = 0; i < s.ChildCount; i++) Child(shapes, s.Children[i], at, turn, up, parts);
                break;
            }
            case BigCompound.Id:
            {
                ref var s = ref shapes.GetShape<BigCompound>(shape.Index);
                for (int i = 0; i < s.ChildCount; i++) Child(shapes, s.Children[i], at, turn, up, parts);
                break;
            }
        }
    }

    private static void Child(Shapes shapes, in CompoundChild child, Vector3 at, Quaternion turn, Vector3 up, List<FloatPart> parts) =>
        Cut(shapes, child.ShapeIndex, at + Vector3.Transform(child.LocalPose.Position, turn), Quaternion.Concatenate(child.LocalPose.Orientation, turn), up, parts);

    private static void Round(Vector3 at, Quaternion turn, Vector3 up, float radius, float half, float volume, List<FloatPart> parts)
    {
        var axis = Vector3.Transform(Vector3.UnitY, turn);
        float rise = MathF.Abs(Vector3.Dot(axis, up)), reach = half / Slices * rise + radius * MathF.Sqrt(MathF.Max(1f - rise * rise, 0f));
        for (int i = 0; i < Slices; i++) parts.Add(new FloatPart(at + axis * (half * ((2 * i + 1f) / Slices - 1f)), volume / Slices, reach));
    }

    /// <summary>Eight smaller boxes.</summary>
    private static void Box(Vector3 at, Quaternion turn, Vector3 up, Vector3 half, List<FloatPart> parts)
    {
        Vector3 x = Vector3.Transform(Vector3.UnitX, turn) * half.X / 2f, y = Vector3.Transform(Vector3.UnitY, turn) * half.Y / 2f, z = Vector3.Transform(Vector3.UnitZ, turn) * half.Z / 2f;
        float reach = MathF.Abs(Vector3.Dot(x, up)) + MathF.Abs(Vector3.Dot(y, up)) + MathF.Abs(Vector3.Dot(z, up)), volume = half.X * half.Y * half.Z;
        for (int i = 0; i < 8; i++) parts.Add(new FloatPart(at + x * ((i & 1) * 2 - 1) + y * ((i & 2) - 1) + z * ((i >> 2) * 2 - 1), volume, reach));
    }
}
