using System.Collections;
using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Managers;
using Asswipe.Client.Systems.Editor;
using Asswipe.Client.Systems.UI.Screens;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Animation;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Animation;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Physics;
using Asswipe.Shared.Engine;
using Silk.NET.Maths;

namespace Asswipe.IntegrationTests.Scenarios;

/// <summary>"Try it" in the body part editor: a creature that isn't saved walks, bends, bleeds, falls and gets up.</summary>
[Scenario("creature-try", Small = true)]
public static class CreatureTryScenarios
{
    private const string Start = "ClayCrawler";
    static T Sys<T>() where T : class => ScenarioApp.Sys<T>();

    public static IEnumerator Run()
    {
        for (int i = 0; i < 5; i++) yield return null;
        Sys<CreatureEditorSystem>().OpensWith = Start;
        Sys<UiScreenSystem>().Show(CreaturePartsSystem.ScreenId);
        var ed = Sys<CreaturePartsSystem>();
        var tried = Sys<CreatureTrySystem>();
        for (int i = 0; i < 3; i++) yield return null;
        for (int i = 0; i < 2000 && !ed.Settled; i++) yield return null;

        // Alive on the stage, but still while it is worked on.
        Vector3 Head(Arch.Core.Entity e)
        {
            var spine = e.Get<CreatureRigComponent>().Spine;
            var at = SkeletonHierarchy.BoneMap(e)[spine[^1]].Get<TransformComponent>().WorldMatrix;
            return Vector3.Normalize(new Vector3((float)at.M31, (float)at.M32, (float)at.M33));
        }
        var preview = ed.View.Preview;
        var (least, most) = (Head(preview), Head(preview));
        for (float t = 0f; t < 5f; t += ScenarioApp.LastDelta) { least = Vector3.Min(least, Head(preview)); most = Vector3.Max(most, Head(preview)); yield return null; }
        Report.Check("try.alive", (most - least).Length() is > 0.1f and < 1f, $"the head turns {most - least}");

        // One leg is longer than in the file, and that isn't saved.
        var leg = ed.Assembly.Joints[0];
        void Resize(float scale)
        {
            ed.Assembly.TryPose(leg, out var at, out var turn);
            ed.Transform(ed.View.Origin + at.ToDouble(), turn, scale);
        }
        ed.Select(leg);
        Resize(leg.Scale * 1.05f);
        for (int i = 0; i < 2000 && !ed.Settled; i++) yield return null;
        bool changed = ed.Changed;
        tried.Handle("try:start");
        var it = tried.Creature;
        for (int i = 0; i < 600 && !(it.Has<CreatureRigComponent>() && it.Get<CreatureRigComponent>().Spine.Length > 0); i++) yield return null;
        for (float t = 0f; t < 12f; t += ScenarioApp.LastDelta) yield return null;
        var origin = ed.View.Origin;
        var stands = it.Get<TransformComponent>().Position - origin;
        Report.Check("try.stands", changed && tried.Active && it.Get<CombatMovementComponent>().Grounded && Math.Abs(stands.Y) < 0.1 && ed.View.Preview.Get<TransformComponent>().Position.Y < origin.Y - 100, $"{stands} {ed.StatusText}");

        tried.Walk = Vector3.UnitX;
        for (float t = 0f; t < 4f; t += ScenarioApp.LastDelta) yield return null;
        tried.Walk = Vector3.Zero;
        var walked = it.Get<TransformComponent>().Position - origin;
        Report.Check("try.walks", walked.X > stands.X + 0.8 && Math.Abs(walked.Y) < 0.15 && Vector3D.Distance(ed.View.PreciseFocus, walked + new Vector3D<double>(0, 1, 0)) < 0.2, $"{stands} to {walked}");
        for (float t = 0f; t < 1f; t += ScenarioApp.LastDelta) yield return null;

        // Every joint bends, one after another.
        var bones = SkeletonHierarchy.BoneMap(it).Values.ToList();
        var rest = bones.Select(b => b.Get<TransformComponent>().Rotation).ToArray();
        var bent = new float[bones.Count];
        tried.Handle("try:bend");
        for (float t = 0f; t < 6f; t += ScenarioApp.LastDelta)
        {
            for (int i = 0; i < bones.Count; i++) bent[i] = MathF.Max(bent[i], 1f - MathF.Abs(Quaternion.Dot(rest[i], bones[i].Get<TransformComponent>().Rotation)));
            yield return null;
        }
        tried.Handle("try:bend");
        Report.Check("try.bends", bent.Count(b => b > 0.01f) >= 3 && !tried.Bending, $"{bent.Count(b => b > 0.01f)} of {bones.Count} bones");
        for (float t = 0f; t < 1f; t += ScenarioApp.LastDelta) yield return null;

        // A cut from above.
        var over = it.Get<TransformComponent>().Position + new Vector3D<double>(0, 3, 0);
        bool cut = tried.CutAt(over, -Vector3.UnitY);
        for (float t = 0f; t < 1f; t += ScenarioApp.LastDelta) yield return null;
        int wounds = it.Has<WoundsComponent>() ? it.Get<WoundsComponent>().List.All.Count() : 0;
        Report.Check("try.cut", cut && wounds > 0, $"{wounds} wounds");

        tried.Handle("try:drop");
        for (float t = 0f; t < 2f; t += ScenarioApp.LastDelta) yield return null;
        bool limp = it.Has<RagdollComponent>() && it.Get<RagdollComponent>().Mode == RagdollMode.Limp;
        double lowest = bones.Min(b => b.Get<TransformComponent>().WorldMatrix.M42) - origin.Y, highest = bones.Max(b => b.Get<TransformComponent>().WorldMatrix.M42) - origin.Y;
        tried.Handle("try:drop");
        for (float t = 0f; t < 1.5f; t += ScenarioApp.LastDelta) yield return null;
        Report.Check("try.drop", limp && lowest > -0.1 && highest < 0.9 && it.Get<RagdollComponent>().Mode == RagdollMode.Animated, $"it lies {lowest:0.00} to {highest:0.00} m over the floor");

        // Work on it, and it is back on the stage.
        ed.Select(leg);
        Resize(leg.Scale * 1.05f);
        for (float t = 0f; t < 0.3f; t += ScenarioApp.LastDelta) yield return null;
        Report.Check("try.back", !tried.Active && !it.IsAlive() && ed.Changed && Vector3D.Distance(ed.View.Preview.Get<TransformComponent>().Position, origin) < 0.01);
    }
}
