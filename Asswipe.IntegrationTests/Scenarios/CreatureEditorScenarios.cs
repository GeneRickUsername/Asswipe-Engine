using System.Collections;
using System.Numerics;
using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.Body;
using Asswipe.Client.Systems.Editor;
using Asswipe.Client.Systems.UI.Screens;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Animation;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Physics;
using Asswipe.Shared.Components.UI;
using Asswipe.Shared.Physics;
using Asswipe.Shared.Prototypes.Physics;
using Asswipe.Shared.Systems.Body;
using Asswipe.Shared.YAML;
using Silk.NET.Maths;

namespace Asswipe.IntegrationTests.Scenarios;

/// <summary>Puts organs into a creature in the Creature Editor, sizes them, saves it as a new one and shoots that. Every check prints a RESULT line.</summary>
[Scenario("creature-editor", Small = true)]
public static class CreatureEditorScenarios
{
    private const string Made = "ScenarioCreature";
    static T Sys<T>() where T : class => ScenarioApp.Sys<T>();

    public static IEnumerator Run()
    {
        string file = Path.Combine(PoseAuthoring.ResolveSourcePrototypesDirectory(), OrganAuthoring.Folder, Made + ".yml");
        if (File.Exists(file)) File.Delete(file);
        for (int i = 0; i < 5; i++) yield return null;
        bool shown = Sys<UiScreenSystem>().Show(CreatureEditorSystem.ScreenId);
        Report.Check("editor", shown);
        if (!shown) yield break;

        var ed = Sys<CreatureEditorSystem>();
        for (int i = 0; i < 600 && !(ed.Ready && ed.SkinReady); i++) yield return null;
        for (int i = 0; i < 3; i++) yield return null;
        var organs = ed.Organs;
        Report.Check("organs.loaded", ed.Ready && ed.SkinReady && organs.All.Count == 10 && organs.Clips.Count == 10 && !organs.Clips.Any(c => c.Outside),
            string.Join("; ", organs.All.Zip(organs.Clips, (o, c) => $"{o.Id} {c}")));
        var panel = Sys<PrototypeManager>().FindWidget(Sys<UiScreenSystem>().CurrentRoot, "Panel").Get<WidgetRectComponent>().ComputedSize;
        Report.Check("panel.fits", panel.Y is > 300f and < 700f, $"{panel}");

        // From the front, a little off the middle of the chest.
        OrganDefinition Organ(string id) => organs.All.Find(o => o.Id == id)!;
        organs.TryPose(Organ("LungL"), out var lung);
        var way = -Vector3.UnitZ;
        Vector3D<double> InFrontOf(Vector3D<double> p) => p + new Vector3D<double>(0, 0, 3);

        // The heart goes where the lung is: into the chest, as deep as the middle of it.
        ed.Select(organs.All.IndexOf(Organ("Heart")));
        ed.Handle("cre:place");
        bool nothing = ed.PlaceAt(InFrontOf(lung.Center) + new Vector3D<double>(5, 0, 0), way);
        Report.Check("place.nothing-there", !nothing && ed.Placing);
        bool put = ed.PlaceAt(InFrontOf(lung.Center), way);
        organs.TryPose(Organ("Heart"), out var heart);
        for (int i = 0; i < 2; i++) yield return null;
        int at = organs.All.IndexOf(Organ("Heart"));
        Report.Check("place.inside", put && !ed.Placing && ed.Changed && Organ("Heart").Bone == "chest" && !organs.Clips[at].Outside && Math.Abs(heart.Center.X - lung.Center.X) < 0.01,
            $"{Organ("Heart").Bone} {heart.Center - lung.Center} {organs.Clips[at]}");
        Report.Check("clip.organ", organs.Clips[at].Organ == "LungL", organs.Clips[at].ToString());

        // Lungs come in pairs.
        ed.Handle("cre:revert");
        for (int i = 0; i < 600 && !(ed.Ready && ed.SkinReady); i++) yield return null;
        foreach (string id in new[] { "LungL", "LungR" }) { ed.Select(organs.All.IndexOf(Organ(id))); ed.Handle("cre:remove"); }
        var kinds = Sys<PrototypeManager>().TryIndex<Asswipe.Shared.Prototypes.Body.CreatureEditorRulesPrototype>("Default")!.Organs;
        ed.PickKind(kinds.FindIndex(o => o.Kind == OrganKind.Lung));
        ed.Handle("cre:add");
        organs.TryPose(Organ("Heart"), out heart);
        put = ed.PlaceAt(InFrontOf(lung.Center), way);
        bool both = Organ("LungL") != null && Organ("LungR") != null;
        ColliderPose left = default, right = default;
        if (both) { organs.TryPose(Organ("LungL"), out left); organs.TryPose(Organ("LungR"), out right); }
        double middle = ed.PreviewEntity.Get<Asswipe.Shared.Components.TransformComponent>().Position.X;
        Report.Check("place.pair", put && both && organs.All.Count == 10 && Math.Abs(left.Center.X + right.Center.X - 2 * middle) < 0.002 && left.Center.X - middle > 0.03, $"{left.Center.X - middle} {right.Center.X - middle}");
        if (!both) yield break;

        // Small it fits, and big it comes out of the skin. The other side does the same.
        ed.Select(organs.All.IndexOf(Organ("LungL")));
        ed.Transform(left, new Vector3(0.01f));
        for (int i = 0; i < 2; i++) yield return null;
        at = organs.All.IndexOf(Organ("LungL"));
        Report.Check("clip.small-fits", organs.Clips[at] is { Skin: 0f, Outside: false }, organs.Clips[at].ToString());
        ed.Transform(new ColliderPose(left.Center + new Vector3D<double>(0.01, 0.02, 0), left.Rotation), new Vector3(0.2f));
        for (int i = 0; i < 2; i++) yield return null;
        organs.TryPose(Organ("LungL"), out left);
        organs.TryPose(Organ("LungR"), out right);
        Report.Check("clip.skin", organs.Clips[at].Skin > 0.03f, organs.Clips[at].ToString());
        Report.Check("mirror.follows", Organ("LungR").HalfExtents == new Vector3(0.2f) && Math.Abs(left.Center.X + right.Center.X - 2 * middle) < 0.002 && Math.Abs(left.Center.Y - right.Center.Y) < 0.002);

        // A shot that at most grazes the heart goes through it once it is bigger, in the editor and in the game.
        ed.Handle("cre:revert");
        for (int i = 0; i < 600 && !(ed.Ready && ed.SkinReady); i++) yield return null;
        ed.Select(organs.All.IndexOf(Organ("Heart")));
        organs.TryPose(Organ("Heart"), out heart);
        var beside = new Vector3D<double>(0, -0.09, 0);
        bool Aimed() => ed.ShotThrough(InFrontOf(heart.Center) + beside, way).Contains(organs.All.IndexOf(Organ("Heart")));
        bool before = Aimed();
        ed.Transform(heart, new Vector3(0.12f));
        Report.Check("shot.editor", !before && Aimed(), $"before {before}, after {Aimed()}");

        bool saved = ed.Save(Made);
        Report.Check("save.new", saved && File.Exists(file) && ed.View.PreviewPrototype == Made && !ed.Changed, ed.StatusText);
        File.Delete(file);
        if (Directory.Exists(Path.GetDirectoryName(file)) && !Directory.EnumerateFileSystemEntries(Path.GetDirectoryName(file)!).Any()) Directory.Delete(Path.GetDirectoryName(file)!);
        if (!saved) yield break;

        var targets = new Dictionary<string, Entity>();
        foreach (string id in new[] { CreatureEditorSystem.DefaultPrototype, Made })
            targets[id] = ed.View.SpawnStripped(id, ed.View.Origin + new Vector3D<double>(targets.Count * 4 + 4, 0, 0), Quaternion.Identity, out _);
        for (int i = 0; i < 600 && targets.Values.Any(t => Sys<BodySystem>().Organs(t).Count < 10); i++) yield return null;
        for (int i = 0; i < 3; i++) yield return null;
        var lost = targets.ToDictionary(t => t.Key, t => Shot(t.Value));
        Report.Check("shot.game", lost[CreatureEditorSystem.DefaultPrototype] >= 0f && lost[Made] > 2f * lost[CreatureEditorSystem.DefaultPrototype], string.Join(", ", lost.Select(l => $"{l.Key} lost {l.Value}")));

        // A creature that is joined from parts loads like any other, and an organ goes into its arm.
        ed.LoadCreature("ClayGrub");
        for (int i = 0; i < 600 && !(ed.Ready && ed.SkinReady); i++) yield return null;
        for (int i = 0; i < 2; i++) yield return null;
        bool ready = ed.Ready && ed.SkinReady && ed.View.PreviewPrototype == "ClayGrub";
        Report.Check("joined.loaded", ready && organs.All.Count == 2 && organs.Clips.All(c => c is { Skin: 0f, Outside: false }), string.Join("; ", organs.All.Zip(organs.Clips, (o, c) => $"{o.Id} {c}")));
        if (!ready) yield break;
        Organ("Heart").HalfExtents = new Vector3(0.02f);
        ed.Select(organs.All.IndexOf(Organ("Heart")));
        organs.TryPose(Organ("Heart"), out heart);
        ed.Handle("cre:place");
        put = ed.PlaceAt(InFrontOf(heart.Center) + new Vector3D<double>(0.45, 0, 0), way);
        Report.Check("joined.arm", put && Organ("Heart").Bone is "upper_arm.L" or "forearm.L", $"{put} {Organ("Heart").Bone}");

        // What the heart loses to a shot as far beside the usual heart's middle as in the editor.
        float Shot(Entity body)
        {
            var bodies = Sys<BodySystem>();
            if (!bodies.TryGetOrgan(body, OrganKind.Heart, out var organ)) return -1f;
            var center = bodies.OrganWorldCenter(organ, out _);
            float health = organ.Get<OrganComponent>().Health;
            bodies.RouteDamage(body, center + beside + new Vector3D<double>(0, 0, 0.2), way, 5f, 0.4f, HitZone.Chest);
            return health - organ.Get<OrganComponent>().Health;
        }
    }
}
