using System.Collections;
using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Graphics.Creatures;
using Asswipe.Client.Managers;
using Asswipe.Client.Systems.Editor;
using Asswipe.Client.Systems.UI.Screens;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Animation;
using Asswipe.Shared.Components.Bones;
using Asswipe.Shared.Components.Graphics;
using Asswipe.Shared.Components.Mesh;
using Asswipe.Shared.Components.UI;
using Asswipe.Shared.Prototypes.Body;
using Asswipe.Shared.Systems.Body;
using Asswipe.Shared.YAML;
using Silk.NET.Maths;

namespace Asswipe.IntegrationTests.Scenarios;

/// <summary>Puts body parts on a creature in the editor, changes them, and saves it as a new one. Every check prints a RESULT line.</summary>
[Scenario("creature-parts", Small = true)]
public static class CreaturePartsScenarios
{
    private const string Made = "ScenarioParts", Start = "ClayGrub";
    static T Sys<T>() where T : class => ScenarioApp.Sys<T>();

    public static IEnumerator Run()
    {
        string file = Path.Combine(PoseAuthoring.ResolveSourcePrototypesDirectory(), CreatureAuthoring.Folder, Made + ".yml");
        if (File.Exists(file)) File.Delete(file);
        for (int i = 0; i < 5; i++) yield return null;
        Sys<CreatureEditorSystem>().OpensWith = Start;
        bool shown = Sys<UiScreenSystem>().Show(CreaturePartsSystem.ScreenId);
        var ed = Sys<CreaturePartsSystem>();
        for (int i = 0; i < 3; i++) yield return null;
        for (int i = 0; i < 2000 && !ed.Settled; i++) yield return null;
        var joints = ed.Assembly.Joints;
        int Bones() => ed.View.Preview.Has<SkeletonComponent>() ? ed.View.Preview.Get<SkeletonComponent>().BoneCount : 0;
        Report.Check("parts.loaded", shown && ed.Settled && ed.View.PreviewPrototype == Start && joints.Count == 1 && Bones() == 11, $"{joints.Count} parts, {Bones()} bones: {ed.StatusText}");
        if (!ed.Settled) yield break;
        var panel = Sys<PrototypeManager>().FindWidget(Sys<UiScreenSystem>().CurrentRoot, "Panel").Get<WidgetRectComponent>().ComputedSize;
        Report.Check("parts.panel", panel.Y is > 300f and < 700f, $"{panel}");

        // Another pair of arms, lower on the body, from the side.
        var way = -Vector3.UnitX;
        Vector3D<double> Beside(float y, float z = 0f) => ed.View.Origin + new Vector3D<double>(3, y, z);
        ed.PickKind("ClayArm");
        ed.Handle("part:add");
        bool nothing = ed.PlaceAt(Beside(5f), way);
        bool put = ed.PlaceAt(Beside(0.5f), way);
        for (int i = 0; i < 2000 && !ed.Settled; i++) yield return null;
        var arm = ed.Selected!;
        Report.Check("parts.add", !nothing && put && joints.Count == 2 && arm.Mirror && arm.Bone is "hips" or "spine" && ed.Assembly.Last!.Problems.Count == 0 && Bones() == 17,
            $"{arm.Bone} {arm.Offset}, {Bones()} bones, {string.Join("; ", ed.Assembly.Last!.Problems.Values)}");

        // Clay: the neck gets longer and takes the head along, the hands go out, and the hips get thick.
        Vector3 Bone(string name) => ed.Assembly.Last!.BoneAt(name)!.Value.Translation;
        var (headAt, handAt, otherAt) = (Bone("head"), Bone("hand.L"), Bone("hand.R"));
        ed.Select(null);
        ed.ShapeBall(4, ed.View.Origin + (headAt + new Vector3(0.1f, 0.2f, 0)).ToDouble(), 0.15f);
        ed.ShapeBall(0, ed.View.Origin + Bone("hips").ToDouble(), 0.25f);
        ed.Select(joints[0]);
        ed.ShapeBall(2, ed.View.Origin + (handAt + new Vector3(0.1f, 0.1f, 0)).ToDouble(), 0.055f);
        for (int i = 0; i < 2000 && !ed.Settled; i++) yield return null;
        bool same = Vector3.Distance(Bone("hand.L") - handAt, new Vector3(0.1f, 0.1f, 0)) < 1e-3f && Vector3.Distance(Bone("hand.R") - otherAt, new Vector3(-0.1f, 0.1f, 0)) < 1e-3f;
        Report.Check("parts.clay", same && Vector3.Distance(Bone("head") - headAt, new Vector3(0, 0.2f, 0)) < 1e-3f && ed.Assembly.Last!.Problems.Count == 0 && ed.Assembly.Creature.Shape[0].Radius == 0.25f,
            $"head {Bone("head") - headAt}, hands {Bone("hand.L") - handAt} {Bone("hand.R") - otherAt}, {string.Join("; ", ed.Assembly.Last!.Problems.Values)}");

        // Paint: the whole body green, then the first arms blue with spots.
        var paint = Sys<CreaturePaintSystem>();
        ed.Select(null);
        paint.Handle("paint:color 0.1 0.6 0.1");
        ed.Select(joints[0]);
        paint.Handle("paint:color", "0, 0, 1");
        for (int i = 0; i < 3; i++) paint.Handle("paint:pattern");
        for (int i = 0; i < 2000 && !ed.Settled; i++) yield return null;
        for (int i = 0; i < 5; i++) yield return null;
        var skin = ed.Assembly.Last!.Mesh.Vertices;
        var painted = Sys<PrototypeManager>().FindWidget(Sys<UiScreenSystem>().CurrentRoot, "PaintPanel").Get<WidgetRectComponent>().ComputedSize;
        Report.Check("parts.paint", skin.Any(v => v.Color == new Vector4(0, 0, 1, 1)) && skin.Any(v => v.Color == new Vector4(0.1f, 0.6f, 0.1f, 1)) && joints[1].Paint == null && joints[0].Paint!.Pattern == PaintPattern.Spots && painted.Y is > 200f and < 500f, $"panel {painted}");
        ed.Select(arm);

        // As the gizmo does: up, turned and bigger, all in one go.
        ed.Assembly.TryPose(arm, out var at, out var turn);
        float Reach() => ed.Assembly.Last!.Mesh.Vertices.Where(v => v.Position.Y < 0.75f).Max(v => v.Position.X);
        float before = Reach();
        ed.Transform(ed.View.Origin + (at + new Vector3(0, 0.05f, 0)).ToDouble(), turn, 1.3f);
        for (int i = 0; i < 2000 && !ed.Settled; i++) yield return null;
        ed.Assembly.TryPose(arm, out var moved, out _);
        Report.Check("parts.transform", Math.Abs(moved.Y - at.Y - 0.05f) < 1e-3f && arm.Scale == 1.3f && Reach() > before + 0.1f && ed.Assembly.Last!.Problems.Count == 0, $"reach {before} to {Reach()}");

        // In the air it isn't joined, says so, and isn't saved.
        ed.Transform(ed.View.Origin + new Vector3D<double>(1, 0.6, 0), turn, 1.3f);
        for (int i = 0; i < 2000 && !ed.Settled; i++) yield return null;
        Report.Check("parts.problem", ed.Assembly.Last!.Problems.ContainsKey(arm) && Bones() == 11 && !ed.Save(Made) && !File.Exists(file), ed.StatusText);

        // Taken in hand and stopped, it is where it was. Then put back on, on the right: the pair stays a left and a right one.
        ed.Handle("part:place");
        bool off = joints.Count == 1;
        ed.Handle("part:place");
        bool back = joints.Count == 2 && !ed.Placing;
        ed.Handle("part:place");
        for (int i = 0; i < 2000 && !ed.Settled; i++) yield return null;
        put = ed.PlaceAt(ed.View.Origin + new Vector3D<double>(-3, 0.6, 0), Vector3.UnitX);
        for (int i = 0; i < 2000 && !ed.Settled; i++) yield return null;
        ed.Assembly.TryPose(arm, out at, out _);
        Report.Check("parts.move", off && back && put && at.X > 0.02f && ed.Assembly.Last!.Problems.Count == 0 && Bones() == 17, $"{at} {arm.Bone}");

        // Either side picks the pair.
        ed.Select(null);
        bool picked = ed.PickAt(ed.View.Origin + new Vector3D<double>(-0.4, 0.6, 3), -Vector3.UnitZ);
        Report.Check("parts.pick", picked && ed.Selected == arm);

        bool saved = ed.Save(Made);
        for (int i = 0; i < 2000 && !ed.Settled; i++) yield return null;
        Report.Check("parts.save", saved && File.Exists(file) && ed.View.PreviewPrototype == Made && ed.Assembly.Joints.Count == 2 && ed.Assembly.Creature.Shape.Count == 5 && ed.Assembly.Joints[0].Shape.Count == 3 && ed.Assembly.Joints[0].Paint != null && !ed.Changed, ed.StatusText);
        if (File.Exists(file)) File.Delete(file);
        if (!saved) yield break;

        // In the game, and in the organ editor.
        var spawned = ed.View.SpawnStripped(Made, ed.View.Origin + new Vector3D<double>(4, 0, 0), Quaternion.Identity, out _);
        for (int i = 0; i < 600 && !spawned.Has<SkeletonComponent>(); i++) yield return null;
        var mesh = spawned.Has<RenderMeshComponent>() ? Sys<VulkanMeshManager>().GetMesh(spawned.Get<RenderMeshComponent>().MeshId) : null;
        Report.Check("parts.game", mesh?.SkeletonData?.BoneCount == 17, $"{mesh?.SkeletonData?.BoneCount} bones");
        Sys<UiScreenSystem>().Show(CreatureEditorSystem.ScreenId);
        var organs = Sys<CreatureEditorSystem>();
        for (int i = 0; i < 3; i++) yield return null;
        for (int i = 0; i < 600 && !(organs.Ready && organs.SkinReady); i++) yield return null;
        Report.Check("parts.organs", organs.Ready && organs.SkinReady && organs.View.PreviewPrototype == Made && organs.Organs.All.Count == 2 && organs.Organs.Bones.ContainsKey("hand_2.R"), organs.StatusText);
    }
}
