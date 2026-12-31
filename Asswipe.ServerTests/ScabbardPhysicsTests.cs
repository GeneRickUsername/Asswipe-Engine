using System.Numerics;
using Asswipe.Shared.Combat;
using Xunit;

namespace Asswipe.ServerTests;

public class ScabbardPhysicsTests
{
    [Fact]
    public void DynamicScabbard_ClearsRightThighAndShinCapsulesWithZeroClipping()
    {
        var state = new ScabbardSpringState();
        // Extreme leg-raise / roundhouse / double-leg thigh capsule intersecting right hip exterior!
        ScabbardColliderCapsule[] capsules =
        [
            new(new Vector3(-0.11f, -0.04f, 0.00f), new Vector3(-0.22f, -0.34f, -0.22f), 0.105f), // Right thigh directly in scabbard path!
            new(new Vector3(-0.22f, -0.34f, -0.22f), new Vector3(-0.20f, -0.74f, -0.30f), 0.075f), // Right shin
            new(new Vector3(0.0f, -0.14f, -0.02f), new Vector3(0.0f, 0.06f, -0.01f), 0.145f),      // Pelvis
        ];

        for (int i = 0; i < 20; i++)
        {
            ScabbardPhysicsModel.Step(
                ref state, 1f / 60f, Vector3.Zero, Quaternion.Identity, -Vector3.UnitY,
                drawTiltRad: 0f, sayaBiki01: 0f, capsules);
        }

        float clearance = ScabbardPhysicsModel.MinClearance(state.PitchRad, state.RollRad, ScabbardPhysicsModel.DefaultHingeLocal, capsules);
        Assert.True(clearance >= -0.003f, $"Scabbard clipped into thigh/shin! clearance={clearance:0.000}m");
        // Scabbard must escape OUTWARD (-RollRad) around the outside of the right hip, never inward!
        Assert.True(state.RollRad < -0.12f, $"Expected outward roll clear of thigh, got RollRad={state.RollRad:0.000}");
    }

    [Fact]
    public void DynamicScabbard_RespondsToSprintAccelerationAndIaidoSayaBiki()
    {
        var state = new ScabbardSpringState();
        ReadOnlySpan<ScabbardColliderCapsule> none = ReadOnlySpan<ScabbardColliderCapsule>.Empty;

        // 1. Settle at rest
        for (int i = 0; i < 40; i++)
            ScabbardPhysicsModel.Step(ref state, 1f / 60f, Vector3.Zero, Quaternion.Identity, -Vector3.UnitY, 0f, 0f, none);
        float restPitch = state.PitchRad;

        // 2. Accelerate forward sharply (+Z) -> scabbard swings backward (+PitchRad)!
        Vector3 pos = Vector3.Zero;
        float speed = 0f;
        for (int i = 0; i < 15; i++)
        {
            speed += 12f * (1f / 60f);
            pos += Vector3.UnitZ * (speed * (1f / 60f));
            ScabbardPhysicsModel.Step(ref state, 1f / 60f, pos, Quaternion.Identity, -Vector3.UnitY, 0f, 0f, none);
        }
        Assert.True(state.PitchRad > restPitch + 0.05f, $"Expected inertial swing back on sprint start: rest={restPitch:0.00}, sprint={state.PitchRad:0.00}");

        // 3. Iaido Saya-biki counter-pull tilts & clears the scabbard dynamically!
        var iaidoState = new ScabbardSpringState();
        for (int i = 0; i < 30; i++)
            ScabbardPhysicsModel.Step(ref iaidoState, 1f / 60f, Vector3.Zero, Quaternion.Identity, -Vector3.UnitY, 0f, 1.0f, none);
        Assert.True(iaidoState.PitchRad > restPitch + 0.20f);
        Assert.True(iaidoState.RollRad < -0.15f);
    }
}
