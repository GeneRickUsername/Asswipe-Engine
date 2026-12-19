using System.Numerics;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Combat;

namespace Asswipe.Shared.Combat;

/// <summary>Planning on a copy of a weapon's spring: how long it takes to come back on line.</summary>
public static class WeaponOffsetMath
{
    /// <summary>Seconds (steps of 1/60, at most 3) until the weapon is back on line after <paramref name="kick"/> is added to
    /// <paramref name="offset"/>; 0 when it already is.</summary>
    public static float TimeToLine(WeaponOffset offset, Vector3 kick)
    {
        offset.Kick(kick);
        if (offset.OnLine) return 0f;
        const float dt = 1f / 60f;
        for (int i = 1; i <= 180; i++)
        {
            offset.Step(dt, Vector3.Zero);
            if (offset.OnLine) return i * dt;
        }
        return 3f;
    }
}

