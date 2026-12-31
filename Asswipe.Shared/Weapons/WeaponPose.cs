using System.Numerics;
using Asswipe.Shared.Components.Weapons;
using Asswipe.Shared.Prototypes.Combat;

namespace Asswipe.Shared.Weapons;

/// <summary>Turns the state of a weapon into how its bones are moved. Bones that aren't in the result are at rest.</summary>
public static class WeaponPose
{
    /// <summary>A gun: each part's travel, and which rounds are to be seen.</summary>
    public static void Gun(WeaponMechanism m, in FirearmComponent f, Dictionary<string, BonePose> into)
    {
        into.Clear();
        if (f.Mechanism is not { } s || s.X.Length != m.Parts.Count) return;
        int magazine = m.IndexOf(m.Magazine), bolt = m.IndexOf(m.Bolt);
        for (int i = 0; i < s.X.Length; i++)
        {
            var part = m.Parts[i];
            if (part.Bone.Length == 0) continue;
            float y = i < s.Y.Length ? s.Y[i] : 0f;
            into[part.Bone] = Moved(part, s.X[i], y) with { Hidden = i == magazine && !m.HasCylinder && MechanismHandling.MagazineAway(f, m) };
        }

        if (m.MagazineRound.Length > 0) into[m.MagazineRound] = BonePose.Rest with { Hidden = f.MagazineRounds <= 0 && f.Step != FirearmStep.InsertMagazine };

        // Drive interacting internal parts (springs, sear, disconnector, barrel link, firing pin, slide stop, mag follower/spring)
        // automatically from the live mechanism state so X-ray cutaway shows the real mechanical sequence!
        ApplyInternals(m, in f, s, into);

        if (m.Round.Length == 0) return;
        if (!m.HasCylinder)
        {
            Round(into, m.Round, f.Chamber, bolt >= 0 ? Moved(m.Parts[bolt], s.X[bolt]).Move : Vector3.Zero);
            return;
        }
        for (int i = 0; i < s.Chambers.Length; i++) Round(into, string.Format(m.Round, i), s.Chambers[i], Vector3.Zero);
    }

    /// <summary>A bow with its string pulled back <paramref name="pull"/> metres. <paramref name="at"/> gives where a bone is at rest.</summary>
    public static void Bow(WeaponBow bow, float pull, bool arrow, Func<string, Vector3> at, Dictionary<string, BonePose> into)
    {
        into.Clear();
        Vector3 nock = at(bow.Nock), move = -Vector3.UnitZ * pull;
        into[bow.Nock] = BonePose.Rest with { Move = move };
        into[bow.Arrow] = BonePose.Rest with { Hidden = !arrow };
        foreach (var limb in bow.Limbs)
        {
            var turn = Quaternion.CreateFromAxisAngle(Vector3.UnitX, BowBend.Angle(at(limb.Root), at(limb.Outer), limb.Tip, nock, nock + move));
            into[limb.Root] = into[limb.Outer] = BonePose.Rest with { Turn = turn };
        }
    }

    public static BonePose Moved(MechanismPart part, float x, float y = 0f)
    {
        var axis = part.Axis.LengthSquared() > 1e-8f ? Vector3.Normalize(part.Axis) : Vector3.UnitZ;
        var basePose = part.Motion == MechanismMotion.Turn
            ? BonePose.Rest with { Turn = Quaternion.CreateFromAxisAngle(axis, part.Amount(x)) }
            : BonePose.Rest with { Move = axis * x };
        if (MathF.Abs(y) > 1e-6f && part.AxisY.LengthSquared() > 1e-8f)
            basePose = basePose with { Move = basePose.Move + Vector3.Normalize(part.AxisY) * y };

        if (part.Cam == null || part.Cam.Count == 0) return basePose;

        // Piecewise-linear coupled cam interpolation (e.g., M1911 tilting barrel drop + muzzle rise + twist).
        Vector3 camMove;
        Vector3 camTiltDeg;
        if (part.Cam.Count == 1 || x <= part.Cam[0].At)
        {
            camMove = part.Cam[0].Move;
            camTiltDeg = part.Cam[0].Tilt;
        }
        else if (x >= part.Cam[^1].At)
        {
            camMove = part.Cam[^1].Move;
            camTiltDeg = part.Cam[^1].Tilt;
        }
        else
        {
            camMove = part.Cam[0].Move;
            camTiltDeg = part.Cam[0].Tilt;
            for (int k = 0; k < part.Cam.Count - 1; k++)
            {
                var a = part.Cam[k];
                var b = part.Cam[k + 1];
                if (x >= a.At && x <= b.At)
                {
                    float span = MathF.Max(1e-6f, b.At - a.At);
                    float t = Math.Clamp((x - a.At) / span, 0f, 1f);
                    camMove = Vector3.Lerp(a.Move, b.Move, t);
                    camTiltDeg = Vector3.Lerp(a.Tilt, b.Tilt, t);
                    break;
                }
            }
        }

        const float degToRad = MathF.PI / 180f;
        Quaternion camTurn = Quaternion.CreateFromYawPitchRoll(
            camTiltDeg.Y * degToRad,
            camTiltDeg.X * degToRad,
            camTiltDeg.Z * degToRad);

        return basePose with
        {
            Move = basePose.Move + camMove,
            Turn = Quaternion.Normalize(basePose.Turn * camTurn)
        };
    }

    private static void Round(Dictionary<string, BonePose> into, string bone, ChamberState chamber, Vector3 move)
    {
        into[bone] = BonePose.Rest with { Move = move, Hidden = chamber == ChamberState.Empty };
        into[bone + ".bullet"] = BonePose.Rest with { Hidden = chamber != ChamberState.Live };
    }

    /// <summary>Computes live secondary internal bone poses (spring compression, sear/disconnector, firing pin, barrel link, mag follower/spring).</summary>
    public static void ApplyInternals(WeaponMechanism m, in FirearmComponent f, MechanismState s, Dictionary<string, BonePose> into)
    {
        float Frac(string partName)
        {
            int idx = m.IndexOf(partName);
            if (idx < 0 || idx >= s.X.Length) return 0f;
            float travel = MathF.Max(1e-5f, m.Parts[idx].Travel);
            return Math.Clamp(s.X[idx] / travel, 0f, 1f);
        }

        float slideFrac = Frac(m.Bolt);
        float triggerFrac = Frac(m.Trigger);
        float hammerFrac = Frac(m.Hammer);
        float barrelFrac = Frac("Barrel");

        // Recoil spring compresses smoothly along its length as the slide travels back
        into["recoil_spring"] = BonePose.Rest with { Stretch = 1f - slideFrac * 0.52f };

        // Barrel link swings as the barrel unlocks and drops
        into["barrel_link"] = BonePose.Rest with { Turn = Quaternion.CreateFromAxisAngle(Vector3.UnitX, -barrelFrac * 0.48f) };

        // Firing pin drives forward & compresses its spring when hammer strikes home
        float pinStrike = hammerFrac < 0.08f ? (1f - hammerFrac / 0.08f) : 0f;
        into["firing_pin"] = BonePose.Rest with { Move = Vector3.UnitZ * (pinStrike * 0.0038f) };
        into["firing_pin_spring"] = BonePose.Rest with { Stretch = 1f - pinStrike * 0.18f };

        // Trigger bow pivots the sear; slide moving out of battery pushes the disconnector down
        into["sear"] = BonePose.Rest with { Turn = Quaternion.CreateFromAxisAngle(Vector3.UnitX, -triggerFrac * 0.24f) };
        into["disconnector"] = BonePose.Rest with { Move = new Vector3(0f, -slideFrac * 0.0042f, 0f) };

        // Hammer strut compresses the mainspring inside the grip housing as hammer cocks back
        into["mainspring"] = BonePose.Rest with { Stretch = 1f - hammerFrac * 0.24f };

        // Slide stop pivots up into the slide notch when locked open on empty
        float stopUp = slideFrac > 0.72f && f.MagazineRounds <= 0 ? 1f : 0f;
        into["slide_stop"] = BonePose.Rest with { Turn = Quaternion.CreateFromAxisAngle(Vector3.UnitX, stopUp * 0.22f) };

        // Magazine follower & spring compress proportionally to rounds loaded in the magazine
        float magFill = Math.Clamp(f.MagazineRounds / 7f, 0f, 1f);
        bool magHidden = MechanismHandling.MagazineAway(f, m);
        into["mag_follower"] = BonePose.Rest with
        {
            Move = new Vector3(0f, -magFill * 0.052f, -magFill * 0.016f),
            Hidden = magHidden
        };
        into["mag_spring"] = BonePose.Rest with
        {
            Stretch = 1f - magFill * 0.55f,
            Hidden = magHidden
        };
    }
}
