using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Data.Atmosphere;
using Asswipe.Shared.Data.Blocks;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Body;
using Silk.NET.Maths;

namespace Asswipe.Shared.Systems.Body;

/// <summary>One of a body's lungs and how well it works (0..1).</summary>
public readonly record struct Lung(LungPrototype Kind, float Works);

/// <summary>The rules of breathing, the same for the client that runs a body and the server that runs the rooms. Each lung does an equal part.</summary>
public static class Breath
{
    /// <summary>Share (0..1) of what the body wants that its lungs get from this air.</summary>
    public static float Share(IReadOnlyList<Lung> lungs, in Air air)
    {
        float sum = 0f;
        foreach (var lung in lungs) sum += lung.Works * lung.Kind.ShareAt(air.PressureOf(lung.Kind.TakesIn));
        return lungs.Count == 0 ? 0f : sum / lungs.Count;
    }

    /// <summary>How well the lungs work (0..1), whatever the air.</summary>
    public static float Health(IReadOnlyList<Lung> lungs) => lungs.Count == 0 ? 0f : lungs.Average(l => l.Works);

    /// <summary>Most litres a minute these lungs could ever take in.</summary>
    public static float Most(IReadOnlyList<Lung> lungs) => lungs.Count == 0 ? 0f : lungs.Average(l => l.Works * l.Kind.MostUse);

    /// <summary>Litres of its gas one of the body's lungs takes from this air in some seconds.</summary>
    public static double Taken(in Lung lung, int lungs, in Air air, float wants, float seconds, float scale) =>
        wants / 60.0 * seconds * scale * lung.Works * lung.Kind.ShareAt(air.PressureOf(lung.Kind.TakesIn)) / lungs;

    /// <summary>
    /// Breathes in a zone for some seconds: takes the lungs' gas out and puts back what they make of it. Returns litres taken in.
    /// </summary>
    /// <param name="wants">Litres a minute the body wants. The air decides how much of that it gets.</param>
    /// <param name="scale">How many times faster than real the air is used up.</param>
    public static double In(AirZone zone, in Air air, IReadOnlyList<Lung> lungs, float wants, float seconds, float scale)
    {
        double all = 0.0;
        foreach (var lung in lungs)
        {
            double taken = -zone.Gas.Add(lung.Kind.TakesIn, -Taken(lung, lungs.Count, air, wants, seconds, scale));
            foreach (var (gas, ratio) in lung.Kind.GivesBack) zone.Gas.Add(gas, taken * ratio);
            all += taken;
        }
        return all;
    }

    /// <summary>
    /// The other gases in the blood follow the air, in and out, as fast as the lungs work. What the body makes of its oxygen
    /// leaves the same way, as far as the lungs are up to it; the rest stays in the blood.
    /// </summary>
    /// <param name="litresOfBlood">Blood there is to dissolve them.</param>
    /// <param name="solubility">Litres a litre of blood takes up at normal pressure; 0 for what isn't a gas.</param>
    public static void IntoBlood(FluidContainer blood, float litresOfBlood, in Air air, IReadOnlyList<Lung> lungs, float wants, float seconds,
        float standardPressure, Func<string, float> solubility)
    {
        foreach (var lung in lungs)
        {
            foreach (var (gas, ratio) in lung.Kind.GivesBack)
                blood.Add(gas, wants / 60f * seconds * ratio * (1f - lung.Works) / lungs.Count);

            float mixed = (1f - MathF.Exp(-seconds * lung.Works / MathF.Max(0.01f, lung.Kind.MixSeconds))) / lungs.Count;
            var gases = air.Gases == null ? blood.Contents.Keys.ToList() : blood.Contents.Keys.Union(air.Gases.Keys).ToList();
            foreach (string gas in gases)
            {
                float takesUp = gas == lung.Kind.TakesIn ? 0f : solubility(gas);
                if (takesUp <= 0f) continue;
                float outside = lung.Kind.KeepsOut.Contains(gas) ? 0f : air.PressureOf(gas);
                blood.Add(gas, (takesUp * litresOfBlood * outside / standardPressure - blood.Get(gas)) * mixed);
            }
        }
    }

    /// <summary>Where the body breathes: its head, or that high above its feet while it has no bones.</summary>
    public static Vector3D<double> HeadOf(Entity body, in BreathingComponent breathing)
    {
        if (SkeletonHierarchy.BoneMap(body).TryGetValue(breathing.HeadBone, out var head))
            return SkeletonHierarchy.ComputeWorldMatrix(head).GetTranslation();
        if (!body.Has<TransformComponent>()) return default;
        ref var t = ref body.Get<TransformComponent>();
        return t.Position + Vector3.Transform(Vector3.UnitY * breathing.HeadHeight, t.Rotation).ToDouble();
    }
}
