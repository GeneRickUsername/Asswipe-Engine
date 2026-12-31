using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Cars;
using Asswipe.Shared.Components.Space;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Systems.Space;
using Silk.NET.Maths;

namespace Asswipe.Shared.Systems.Cars;

/// <summary>
/// Aerodynamic lift, drag, stall, control-surface torque, and propulsor thrust solver for modular aircraft
/// built from <see cref="AeroSurfaceComponent"/> and <see cref="AeroPropulsorComponent"/> parts.
/// </summary>
public sealed class AeroFlightSystem : EntitySystem
{
    [Dependency] private SpaceSystem _spaces = default!;
    [Dependency] private ShipSystem _ships = default!;

    private static readonly QueryDescription Ships = new QueryDescription().WithAll<ShipComponent, SpaceComponent>();
    private static readonly QueryDescription Wings = new QueryDescription().WithAll<AeroSurfaceComponent, TransformComponent>();
    private static readonly QueryDescription Engines = new QueryDescription().WithAll<AeroPropulsorComponent, TransformComponent>();

    private const float SeaLevelAirDensity = 1.225f;
    private const float DefaultAirframeMassKg = 1250f;

    private readonly Dictionary<int, List<Entity>> _wingsBySlot = new();
    private readonly Dictionary<int, List<Entity>> _enginesBySlot = new();

    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;
    public override int Order => -194;

    public override void Update(float deltaTime)
    {
        if (deltaTime <= 0f) return;

        foreach (var list in _wingsBySlot.Values) list.Clear();
        foreach (var list in _enginesBySlot.Values) list.Clear();

        Core.World.Query(in Wings, (Entity e) =>
        {
            int slot = _spaces.SlotOf(e);
            if (!_wingsBySlot.TryGetValue(slot, out var list)) _wingsBySlot[slot] = list = new List<Entity>(8);
            list.Add(e);
        });
        Core.World.Query(in Engines, (Entity e) =>
        {
            int slot = _spaces.SlotOf(e);
            if (!_enginesBySlot.TryGetValue(slot, out var list)) _enginesBySlot[slot] = list = new List<Entity>(4);
            list.Add(e);
        });

        Core.World.Query(in Ships, (Entity shipEnt, ref ShipComponent ship, ref SpaceComponent space) =>
        {
            if (!_ships.Decides(shipEnt)) return;
            int slot = space.Slot;
            bool hasWings = _wingsBySlot.TryGetValue(slot, out var wingList) && wingList.Count > 0;
            bool hasEngines = _enginesBySlot.TryGetValue(slot, out var engList) && engList.Count > 0;
            if (!hasWings && !hasEngines) return;

            var motion = ship.Motion;
            Vector3 velWorld = motion.Velocity.ToFloat();
            Quaternion shipRot = new((float)motion.Rotation.X, (float)motion.Rotation.Y, (float)motion.Rotation.Z, (float)motion.Rotation.W);
            if (shipRot.LengthSquared() < 1e-6f) shipRot = Quaternion.Identity;
            else shipRot = Quaternion.Normalize(shipRot);

            Vector3 totalForce = Vector3.Zero;
            Vector3 totalTorque = Vector3.Zero;

            // 1. Propulsor thrust
            if (hasEngines)
            {
                for (int i = 0; i < engList!.Count; i++)
                {
                    Entity engEnt = engList[i];
                    ref var eng = ref engEnt.Get<AeroPropulsorComponent>();
                    var et = engEnt.Get<TransformComponent>();
                    if (eng.Throttle <= 0.001f) continue;

                    eng.SpinRpm = 450f + eng.Throttle * 2400f;
                    Vector3 axisLocal = eng.ThrustAxis.LengthSquared() > 1e-6f ? Vector3.Normalize(eng.ThrustAxis) : -Vector3.UnitZ;
                    Vector3 thrustWorld = Vector3.Transform(Vector3.Transform(axisLocal, et.Rotation), shipRot) * (eng.MaxThrustN * eng.Throttle);
                    totalForce += thrustWorld;
                }
            }

            // 2. Aerodynamic wing lift, drag, and stall
            float speedSq = velWorld.LengthSquared();
            if (hasWings && speedSq > 0.25f)
            {
                float speed = MathF.Sqrt(speedSq);
                Vector3 flowDir = velWorld / speed;
                float q = 0.5f * SeaLevelAirDensity * speedSq;

                for (int i = 0; i < wingList!.Count; i++)
                {
                    Entity wEnt = wingList[i];
                    var wing = wEnt.Get<AeroSurfaceComponent>();
                    var wt = wEnt.Get<TransformComponent>();

                    Quaternion wRot = Quaternion.Normalize(shipRot * wt.Rotation);
                    Vector3 liftNormal = Vector3.Transform(wing.LiftNormal.LengthSquared() > 1e-6f ? Vector3.Normalize(wing.LiftNormal) : Vector3.UnitY, wRot);
                    float sinAlpha = -Vector3.Dot(flowDir, liftNormal);
                    float alpha = MathF.Asin(Math.Clamp(sinAlpha, -1f, 1f));
                    float stallRad = Math.Clamp(wing.StallAngleDeg, 8f, 35f) * (MathF.PI / 180f);

                    // Realistic linear lift up to stall, then smooth post-stall dropoff
                    float effAlpha = alpha + wing.Deflection * (wing.MaxDeflectionDeg * (MathF.PI / 180f)) * 0.45f;
                    float cl = MathF.Abs(effAlpha) <= stallRad
                        ? wing.LiftSlope * effAlpha
                        : MathF.Sign(effAlpha) * wing.LiftSlope * stallRad * MathF.Cos(Math.Clamp((MathF.Abs(effAlpha) - stallRad) * 1.4f, 0f, MathF.PI * 0.48f));

                    float cd = wing.DragCoeff + (cl * cl) * 0.065f;
                    Vector3 liftDir = liftNormal - flowDir * Vector3.Dot(liftNormal, flowDir);
                    if (liftDir.LengthSquared() > 1e-6f) liftDir = Vector3.Normalize(liftDir);

                    Vector3 liftForce = liftDir * (q * wing.WingArea * cl);
                    Vector3 dragForce = -flowDir * (q * wing.WingArea * cd);
                    Vector3 netWingForce = liftForce + dragForce;
                    totalForce += netWingForce;

                    // Moment arm around local origin for natural aerodynamic stability & control torque
                    Vector3 arm = Vector3.Transform(wt.Position.ToFloat(), shipRot);
                    totalTorque += Vector3.Cross(arm, netWingForce) * 0.00045f;
                }
            }

            ship.Motion = motion with
            {
                Velocity = motion.Velocity + (totalForce / DefaultAirframeMassKg * deltaTime).ToDouble(),
                Turning = motion.Turning + totalTorque * deltaTime
            };
        });
    }
}
