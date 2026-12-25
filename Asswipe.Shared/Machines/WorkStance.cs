using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Player;
using Asswipe.Shared.Systems.Movement;
using Silk.NET.Maths;

namespace Asswipe.Shared.Machines;

/// <summary>How far down a character crouches to have its hands at the height of what it works on.</summary>
public static class WorkStance
{
    /// <summary>How far (m) over the work the shoulders are best.</summary>
    public const float Over = 0.45f;
    /// <summary>How far (m) a full crouch lowers the shoulders.</summary>
    public const float Drop = 0.28f;
    private const float Shoulders = 1.42f;

    /// <summary>The crouch (0..1) for work at a height over the feet (m), for shoulders that are this high standing.</summary>
    public static float Stoop(float height, float shoulders = Shoulders) => Math.Clamp((shoulders - Over - height) / Drop, 0f, 1f);

    public static float StoopFor(Entity e, Vector3D<double> work)
    {
        var to = (work - e.Get<TransformComponent>().Position).ToFloat();
        return Stoop(Vector3.Dot(to, CombatMovementSystem.UpOf(e)), e.Has<CharacterRigComponent>() ? e.Get<CharacterRigComponent>().ShoulderHeight : Shoulders);
    }
}
