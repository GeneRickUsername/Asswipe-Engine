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
            into[part.Bone] = Moved(part, s.X[i]) with { Hidden = i == magazine && !m.HasCylinder && s.X[i] >= part.Travel * 0.999f && !MechanismHandling.MagazineShown(f) };
        }

        if (m.MagazineRound.Length > 0) into[m.MagazineRound] = BonePose.Rest with { Hidden = f.MagazineRounds <= 0 && f.Step != FirearmStep.InsertMagazine };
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

    public static BonePose Moved(MechanismPart part, float x)
    {
        var axis = part.Axis.LengthSquared() > 1e-8f ? Vector3.Normalize(part.Axis) : Vector3.UnitZ;
        return part.Motion == MechanismMotion.Turn
            ? BonePose.Rest with { Turn = Quaternion.CreateFromAxisAngle(axis, part.Amount(x)) }
            : BonePose.Rest with { Move = axis * x };
    }

    private static void Round(Dictionary<string, BonePose> into, string bone, ChamberState chamber, Vector3 move)
    {
        into[bone] = BonePose.Rest with { Move = move, Hidden = chamber == ChamberState.Empty };
        into[bone + ".bullet"] = BonePose.Rest with { Hidden = chamber != ChamberState.Live };
    }
}
