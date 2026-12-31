using System.Numerics;
using Asswipe.Shared.Maps;
using Asswipe.Shared.Prototypes.Hands;

namespace Asswipe.Shared.Hands;

/// <summary>
/// Shared pure-math evaluator for authored FABRIK <see cref="HandPositionPrototype"/> targets
/// (both Definite fixed offsets and Procedural rule-driven targets).
/// </summary>
public static class HandPositionMath
{
    public struct Context
    {
        public Vector3 RigPosition;
        public Quaternion RigRotation;
        public Vector3 AnchorPosition;
        public Quaternion AnchorRotation;
        public bool HasAnchor;
        public Vector3 CameraPosition;
        public Quaternion CameraRotation;
        public bool HasCamera;
        public Vector3 FocusPosition;
        public Quaternion FocusRotation;
        public Vector3 OppositeHandPosition;
        public Quaternion OppositeHandRotation;
        public bool HasOppositeHand;
        public Vector3 AimOrigin;
        public Vector3 AimDirection;
        public bool HasAim;
        public Vector3 CursorRayOrigin;
        public Vector3 CursorRayDirection;
        public bool HasCursorRay;
        public float Time;
        public bool LeftHand;
    }

    public readonly struct Result
    {
        public readonly Vector3 Position;
        public readonly Quaternion Rotation;
        public readonly Vector3? Pole;
        public readonly bool UseRotation;
        public readonly bool RigidGrip;
        public readonly bool UseSpring;

        public Result(Vector3 pos, Quaternion rot, Vector3? pole, bool useRot, bool rigid, bool useSpring)
        {
            Position = pos;
            Rotation = rot;
            Pole = pole;
            UseRotation = useRot;
            RigidGrip = rigid;
            UseSpring = useSpring;
        }
    }

    public static Result Evaluate(HandPositionPrototype proto, in Context ctx)
    {
        bool mirrorX = ctx.LeftHand && proto.MirrorForLeftHand && !string.Equals(proto.HandBone, "hand.L", StringComparison.OrdinalIgnoreCase);
        Vector3 localPos = mirrorX ? new Vector3(-proto.Position.X, proto.Position.Y, proto.Position.Z) : proto.Position;
        Vector3 eulerDeg = mirrorX ? new Vector3(proto.RotationDegrees.X, -proto.RotationDegrees.Y, -proto.RotationDegrees.Z) : proto.RotationDegrees;
        Quaternion localRot = MapMath.Euler(eulerDeg);

        Vector3? worldPole = null;
        if (proto.Pole is { } pole)
        {
            Vector3 lp = mirrorX ? new Vector3(-pole.X, pole.Y, pole.Z) : pole;
            worldPole = ctx.RigPosition + Vector3.Transform(lp, ctx.RigRotation);
        }

        if (proto.Mode == HandPositionMode.Definite)
        {
            Vector3 basePos = ctx.HasAnchor ? ctx.AnchorPosition : ctx.RigPosition;
            Quaternion baseRot = ctx.HasAnchor ? ctx.AnchorRotation : ctx.RigRotation;
            Vector3 pos = basePos + Vector3.Transform(localPos, baseRot);
            Quaternion rot = Quaternion.Normalize(Quaternion.Concatenate(localRot, baseRot));
            return new Result(pos, rot, worldPole, proto.UseRotation, proto.RigidGrip, useSpring: false);
        }

        // Procedural rules
        switch (proto.Rule)
        {
            case HandProceduralRule.CursorPlane:
            {
                Vector3 focus = ctx.FocusPosition;
                Quaternion focusRot = ctx.FocusRotation.LengthSquared() > 1e-6f ? Quaternion.Normalize(ctx.FocusRotation) : ctx.RigRotation;
                Vector3 target = focus + Vector3.Transform(localPos, focusRot);
                if (ctx.HasCursorRay)
                {
                    Vector3 planeNormal = ctx.CursorRayOrigin - focus;
                    planeNormal = planeNormal.LengthSquared() > 1e-6f ? Vector3.Normalize(planeNormal) : Vector3.UnitZ;
                    Vector3 planePoint = focus + planeNormal * proto.CursorPlaneOffset;
                    float denom = Vector3.Dot(ctx.CursorRayDirection, planeNormal);
                    if (MathF.Abs(denom) > 1e-4f)
                    {
                        float hitT = Vector3.Dot(planePoint - ctx.CursorRayOrigin, planeNormal) / denom;
                        if (hitT > 0.05f && hitT < 4.0f)
                            target = ctx.CursorRayOrigin + ctx.CursorRayDirection * hitT;
                    }
                    Vector3 rel = target - focus;
                    float len = rel.Length();
                    float maxR = MathF.Max(0.05f, proto.ReachRadius);
                    if (len > maxR) target = focus + rel * (maxR / len);
                }
                Quaternion rot = Quaternion.Normalize(Quaternion.Concatenate(localRot, focusRot));
                return new Result(target, rot, worldPole, proto.UseRotation, proto.RigidGrip, useSpring: true);
            }

            case HandProceduralRule.CameraOffset:
            {
                Vector3 camPos = ctx.HasCamera ? ctx.CameraPosition : ctx.RigPosition + Vector3.UnitY * 1.55f;
                Quaternion camRot = ctx.HasCamera ? ctx.CameraRotation : ctx.RigRotation;
                // Camera looks along -Z, so local +Z in CameraOffset means forward in front of the eyes!
                Vector3 camLocal = new(localPos.X, localPos.Y, -localPos.Z);
                Vector3 pos = camPos + Vector3.Transform(camLocal, camRot);
                Quaternion rot = Quaternion.Normalize(Quaternion.Concatenate(localRot, camRot));
                return new Result(pos, rot, worldPole, proto.UseRotation, proto.RigidGrip, useSpring: false);
            }

            case HandProceduralRule.OppositeHand:
            {
                Vector3 oppPos = ctx.HasOppositeHand ? ctx.OppositeHandPosition : ctx.RigPosition + Vector3.UnitY * 1.1f;
                Quaternion oppRot = ctx.HasOppositeHand ? ctx.OppositeHandRotation : ctx.RigRotation;
                Vector3 pos = oppPos + Vector3.Transform(localPos, oppRot);
                Quaternion rot = Quaternion.Normalize(Quaternion.Concatenate(localRot, oppRot));
                return new Result(pos, rot, worldPole, proto.UseRotation, proto.RigidGrip, useSpring: false);
            }

            case HandProceduralRule.TargetAim:
            {
                Vector3 aimDir = ctx.HasAim && ctx.AimDirection.LengthSquared() > 1e-6f
                    ? Vector3.Normalize(ctx.AimDirection)
                    : Vector3.Transform(Vector3.UnitZ, ctx.RigRotation);
                Vector3 up = Vector3.Transform(Vector3.UnitY, ctx.RigRotation);
                Vector3 right = Vector3.Cross(up, aimDir);
                right = right.LengthSquared() > 1e-6f ? Vector3.Normalize(right) : Vector3.UnitX;
                Vector3 orthoUp = Vector3.Normalize(Vector3.Cross(aimDir, right));
                var aimBasis = new Matrix4x4(
                    right.X, right.Y, right.Z, 0f,
                    orthoUp.X, orthoUp.Y, orthoUp.Z, 0f,
                    aimDir.X, aimDir.Y, aimDir.Z, 0f,
                    0f, 0f, 0f, 1f);
                Quaternion aimRot = Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(aimBasis));
                Vector3 origin = ctx.HasAim ? ctx.AimOrigin : ctx.RigPosition + up * 1.35f;
                Vector3 pos = origin + aimDir * proto.AimDistance + Vector3.Transform(localPos, aimRot);
                Quaternion rot = Quaternion.Normalize(Quaternion.Concatenate(localRot, aimRot));
                return new Result(pos, rot, worldPole, proto.UseRotation, proto.RigidGrip, useSpring: false);
            }

            default: // AnchorRelative (+ optional organic sway)
            {
                Vector3 basePos = ctx.HasAnchor ? ctx.AnchorPosition : ctx.RigPosition;
                Quaternion baseRot = ctx.HasAnchor ? ctx.AnchorRotation : ctx.RigRotation;
                Vector3 sway = Vector3.Zero;
                if (proto.SwayAmplitude > 1e-5f)
                {
                    float w = ctx.Time * proto.SwayFrequency * MathF.Tau;
                    sway = new Vector3(MathF.Sin(w * 0.7f) * 0.5f, MathF.Sin(w), MathF.Cos(w * 0.5f) * 0.35f) * proto.SwayAmplitude;
                }
                Vector3 pos = basePos + Vector3.Transform(localPos + sway, baseRot);
                Quaternion rot = Quaternion.Normalize(Quaternion.Concatenate(localRot, baseRot));
                return new Result(pos, rot, worldPole, proto.UseRotation, proto.RigidGrip, useSpring: false);
            }
        }
    }

    public static void StepSpring(ref Vector3 pos, ref Vector3 vel, Vector3 target, float stiffness, float damping, float dt)
    {
        float clampedDt = Math.Clamp(dt, 1f / 240f, 0.05f);
        Vector3 err = target - pos;
        vel += (err * stiffness - vel * damping) * clampedDt;
        pos += vel * clampedDt;
    }
}
