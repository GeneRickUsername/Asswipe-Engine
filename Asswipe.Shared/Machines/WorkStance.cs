using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Player;
using Asswipe.Shared.Systems.Movement;
using Silk.NET.Maths;

namespace Asswipe.Shared.Machines;

/// <summary>How far down a character crouches, and how far it leans, to have its hands at what it works on.</summary>
public static class WorkStance
{
    /// <summary>How far (m) over the work the shoulders are best.</summary>
    public const float Over = 0.45f;
    /// <summary>How far (m) a full crouch lowers the shoulders.</summary>
    public const float Drop = 0.28f;
    /// <summary>How high (m) the shoulders of a standing body are.</summary>
    public const float Shoulders = 1.42f;
    /// <summary>How far (m) from between the shoulders a hand works without leaning, and the farthest a lean goes (degrees).</summary>
    public const float Arm = 0.48f, MostLean = 22f;
    /// <summary>The farthest it leans (degrees) over a panel with no control under the cursor: farther, the head gets into view.</summary>
    public const float IdleLean = 12f;

    /// <summary>The crouch (0..1) for work at a height over the feet (m), for shoulders that are this high standing.</summary>
    public static float Stoop(float height, float shoulders = Shoulders) => Math.Clamp((shoulders - Over - height) / Drop, 0f, 1f);

    /// <summary>The lean (degrees forward, and to the left) that brings the shoulders within an arm of a point.</summary>
    /// <param name="to">From the feet to the point, in the body's space (m): X to its left, Y up, Z ahead.</param>
    /// <param name="most">The farthest it goes (degrees).</param>
    public static Vector2 Lean(Vector3 to, float shoulders, float most = MostLean)
    {
        var level = new Vector2(to.Z, to.X);
        float far = level.Length(), high = to.Y - shoulders;
        float over = far - MathF.Sqrt(MathF.Max(0f, Arm * Arm - high * high));
        return over <= 0f || far < 1e-3f ? Vector2.Zero : level / far * MathF.Min(most, MathF.Atan(over / shoulders) * 180f / MathF.PI);
    }

    public static float StoopFor(Entity e, Vector3D<double> work)
    {
        var to = (work - e.Get<TransformComponent>().Position).ToFloat();
        return Stoop(Vector3.Dot(to, CombatMovementSystem.UpOf(e)), e.Has<CharacterRigComponent>() ? e.Get<CharacterRigComponent>().ShoulderHeight : Shoulders);
    }
}
