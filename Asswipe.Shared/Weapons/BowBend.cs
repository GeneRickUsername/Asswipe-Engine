using System.Numerics;

namespace Asswipe.Shared.Weapons;

/// <summary>How far a bow's limb bends for a string that can't stretch.</summary>
public static class BowBend
{
    /// <summary>
    /// The angle (radians, about +X, for each of the limb's two bones) that keeps the string from <paramref name="tip"/> as long as it is at rest
    /// when its middle goes from <paramref name="nock"/> to <paramref name="pulled"/>. All in the weapon's frame.
    /// </summary>
    public static float Angle(Vector3 root, Vector3 outer, Vector3 tip, Vector3 nock, Vector3 pulled)
    {
        float length = Vector3.Distance(tip, nock), sign = tip.Y >= root.Y ? -1f : 1f;
        float low = 0f, high = 1.2f;
        for (int i = 0; i < 24; i++)
        {
            float mid = (low + high) * 0.5f;
            if (Vector3.Distance(TipAt(root, outer, tip, sign * mid), pulled) > length) low = mid;
            else high = mid;
        }
        return sign * high;
    }

    public static Vector3 TipAt(Vector3 root, Vector3 outer, Vector3 tip, float angle)
    {
        var turn = Quaternion.CreateFromAxisAngle(Vector3.UnitX, angle);
        return root + Vector3.Transform(outer - root + Vector3.Transform(tip - outer, turn), turn);
    }
}
