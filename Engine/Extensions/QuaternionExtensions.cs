using System.Numerics;

public static class QuaternionExtensions
{
    public static Quaternion CreateFromTwoVectors(Vector3 from, Vector3 to)
    {
        from = Vector3.Normalize(from);
        to = Vector3.Normalize(to);

        float dot = Vector3.Dot(from, to);

        // 1. Parallel / Same direction (0 degree rotation)
        if (dot >= 0.999999f)
        {
            return Quaternion.Identity;
        }

        // 2. Opposite direction (180 degree rotation around any orthogonal axis)
        if (dot <= -0.999999f)
        {
            Vector3 orthogonal = Vector3.Cross(from, Vector3.UnitX);
            if (orthogonal.LengthSquared() < 0.000001f)
            {
                orthogonal = Vector3.Cross(from, Vector3.UnitY);
            }
            orthogonal = Vector3.Normalize(orthogonal);
            return Quaternion.CreateFromAxisAngle(orthogonal, MathF.PI);
        }

        // 3. General case: Half-angle quaternion formula
        Vector3 cross = Vector3.Cross(from, to);
        float w = MathF.Sqrt((1.0f + dot) * 2.0f);
        float invW = 1.0f / w;

        return new Quaternion(
            cross.X * invW,
            cross.Y * invW,
            cross.Z * invW,
            w * 0.5f
        );
    }
}
