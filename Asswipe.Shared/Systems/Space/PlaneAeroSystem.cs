using System.Numerics;
using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Shared.Components.Craft;
using Asswipe.Shared.Components.Space;
using Asswipe.Shared.Engine;

namespace Asswipe.Shared.Systems.Space;

/// <summary>
/// Aerodynamic lift, drag, and thruster propulsion boost for continuous-hull aircraft (<see cref="WingAssemblyComponent"/>).
/// Runs at PrePhysics / 13 right after <see cref="ShipDriveSystem"/> (12) so lift and drag feed directly into <see cref="ShipSystem.Asked"/>.
/// </summary>
public sealed class PlaneAeroSystem : EntitySystem
{
    [Dependency] private SpaceSystem _spaces = default!;
    [Dependency] private ShipSystem _ships = default!;

    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;
    public override int Order => 13;

    private static readonly QueryDescription Wings = new QueryDescription().WithAll<WingAssemblyComponent>();
    private static readonly QueryDescription Ships = new QueryDescription().WithAll<ShipComponent, SpaceComponent>();

    private readonly Dictionary<int, (float Lift, float Drag, float Thrust)> _aero = new();

    public override void Update(float deltaTime)
    {
        _aero.Clear();
        Core.World.Query(in Wings, (Entity wingEntity, ref WingAssemblyComponent wc) =>
        {
            var wing = wc.Resolve();
            wing.ComputeAerodynamics(out float area, out _, out float liftSlope);
            int slot = _spaces.SlotOf(wingEntity);
            var acc = _aero.GetValueOrDefault(slot);
            _aero[slot] = (acc.Lift + area * liftSlope * 0.25f, acc.Drag + area * 0.08f, acc.Thrust);
        });

        if (_aero.Count == 0) return;

        Core.World.Query(in Ships, (Entity shipEntity, ref ShipComponent ship, ref SpaceComponent space) =>
        {
            if (!_aero.TryGetValue(space.Slot, out var a)) return;
            var (push, turn) = _ships.Asked.GetValueOrDefault(space.Slot);

            Quaternion rot = new((float)ship.Motion.Rotation.X, (float)ship.Motion.Rotation.Y, (float)ship.Motion.Rotation.Z, (float)ship.Motion.Rotation.W);
            Vector3 worldVel = new((float)ship.Motion.Velocity.X, (float)ship.Motion.Velocity.Y, (float)ship.Motion.Velocity.Z);
            Vector3 localVel = Vector3.Transform(worldVel, Quaternion.Inverse(rot));

            var aeroPush = ComputeAeroAcceleration(localVel, push, a.Lift, a.Drag, a.Thrust);
            _ships.Asked[space.Slot] = (push + aeroPush, turn);
        });
    }

    public static Vector3 ComputeAeroAcceleration(Vector3 localVel, Vector3 askedPush, float wingLift, float wingDrag, float thrusterPush)
    {
        Vector3 delta = Vector3.Zero;

        if (thrusterPush > 0f && MathF.Abs(askedPush.Z) > 0.05f)
        {
            float throttleSign = MathF.Sign(askedPush.Z);
            float throttleMag = Math.Clamp(MathF.Abs(askedPush.Z) / 10f, 0.25f, 1.5f);
            delta.Z += throttleSign * thrusterPush * throttleMag;
        }

        float fwdSpeed = MathF.Max(0f, -localVel.Z);
        if (wingLift > 0f && fwdSpeed > 2f)
        {
            float aoa = Math.Clamp(-localVel.Y / MathF.Max(fwdSpeed, 5f) + 0.10f, -0.35f, 0.55f);
            float liftAccel = Math.Clamp(0.018f * fwdSpeed * fwdSpeed * wingLift * aoa, -12f, 24f);
            delta.Y += liftAccel;
        }

        float speed = localVel.Length();
        if (wingDrag > 0f && speed > 0.5f)
        {
            float dragMag = MathF.Min(speed * 0.8f, 0.004f * speed * speed * wingDrag);
            delta -= Vector3.Normalize(localVel) * dragMag;
            delta.X -= localVel.X * MathF.Min(2.5f, wingLift * 0.12f);
        }

        return delta;
    }
}
