using Asswipe.Engine;
using Asswipe.Engine.Extensions;
using System.Collections;
using System.Numerics;
using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Client.Engine;
using Asswipe.Client.Systems.Editor;
using Asswipe.Client.Systems.UI;
using Asswipe.Client.Systems.UI.Screens;
using Asswipe.Shared.Components.UI;
using Asswipe.Shared.Engine;
using Asswipe.Shared.YAML;
using Silk.NET.Input;
using Silk.NET.Maths;

namespace Asswipe.IntegrationTests.Scenarios;

/// <summary>Opens every editor in a 1280 x 720 window. Every check prints a RESULT line.</summary>
[Scenario("editor-screens", Small = true)]
public static class EditorScreensScenarios
{
    /// <summary>The editors, what Ctrl+Z goes by in them, and an edit to try: a button, or a value field with what to type. Then the lists that load something else.</summary>
    private static readonly (string Screen, Func<EditorUndo> Edits, string Action, string Text, string Lists)[] Editors =
    [
        ("AnimationEditor", () => Sys<AnimationEditorSystem>().Edits, "anim:effector-remove", "", "anim:pose-dropdown"),
        ("ColliderEditor", () => Sys<ColliderEditorSystem>().Edits, "col:body-remove", "", "col:proto-dropdown"),
        ("CreatureEditor", () => Sys<CreatureEditorSystem>().Edits, "cre:remove", "", "cre:creature-dropdown"),
        ("PlantEditor", () => Sys<PlantEditorSystem>().Edits, "plt:seed", "", "plt:plant-dropdown"),
        ("HullEditor", () => Sys<HullEditorSystem>().Edits, "hull:deck", "", "hull:hull-dropdown"),
        ("CreatureParts", () => Sys<CreaturePartsSystem>().Edits, "part:remove", "", "part:creature-dropdown"),
        ("ArmorEditor", () => Sys<ArmorEditorSystem>().Edits, "arm:layer-add", "", "arm:piece-dropdown arm:profile-dropdown"),
        ("InventoryEditor", () => Sys<InventoryEditorSystem>().Edits, "inv:armor-remove", "", "inv:inv-dropdown"),
        ("ConstraintsEditor", () => Sys<ConstraintsEditorSystem>().Edits, "ik:chain-remove", "", "ik:proto-dropdown"),
        ("WeaponEditor", () => Sys<WeaponEditorSystem>().Edits, "wpn:part-add", "", "wpn:weapon-dropdown"),
        ("ProceduralEditor", () => Sys<ProceduralEditorSystem>().Edits, "proc:prop-set", "0.77", "proc:proto-dropdown"),
        ("HandPoseEditor", () => Sys<HandPoseEditorSystem>().Edits, "handpose:mode", "", ""),
        ("ArmorWorkshop", () => Sys<ArmorWorkshopSystem>().Edits, "aw:pal:5", "", ""),
        ("ArmsWorkshop", () => Sys<WorkbenchSystem>().Edits, "wb:mech-add-part", "", "wb:entity:1"),
        ("ClothingWorkshop", () => Sys<ClothingWorkshopSystem>().Edits, "cloth:add-soft", "", "cloth:garment-dropdown"),
    ];

    static T Sys<T>() where T : class => ScenarioApp.Sys<T>();

    private static IEnumerable<Entity> Shown(Entity widget)
    {
        if (!WidgetTree.IsVisible(widget)) yield break;
        yield return widget;
        foreach (var child in widget.Get<WidgetComponent>().Children)
            foreach (var below in Shown(child)) yield return below;
    }

    public static IEnumerator Run()
    {
        var size = new Vector2D<int>(1280, 720);
        var before = Input.FramebufferSize;
        for (int i = 0; i < 5; i++) yield return null;
        var screens = Sys<UiScreenSystem>();
        foreach (var (id, edits, action, typed, lists) in Editors)
        {
            screens.Show(id);
            for (int i = 0; i < 25; i++) { Input.SetFramebufferSize(size, size); yield return null; }
            var root = screens.CurrentRoot;
            var all = Shown(root).Where(w => w.Has<WidgetRectComponent>()).ToList();
            Vector4 Rect(Entity w) { var r = w.Get<WidgetRectComponent>(); return new Vector4(r.ComputedPosition, r.ComputedSize.X, r.ComputedSize.Y); }
            string Name(Entity w) => w.Has<WidgetClickActionComponent>() ? w.Get<WidgetClickActionComponent>().Action : w.Get<WidgetComponent>().Name;
            var off = all.Where(w => w.Has<WidgetClickActionComponent>() && Rect(w) is var r && (r.Y + r.W > 720.5f || r.X + r.Z > 1280.5f)).Select(Name).ToList();
            Report.Check($"{id}.fits", screens.CurrentScreen == id && off.Count == 0, string.Join(", ", off));
            var help = all.FirstOrDefault(w => w.Get<WidgetComponent>().Name == "HelpLabel");
            Report.Check($"{id}.help", !help.IsAlive() || Rect(help).Z <= 1280f, help.IsAlive() ? $"{Rect(help)}" : "none");

            // What is edited is in the middle of the room that the panels leave.
            float left = 0f, right = 1280f;
            foreach (var w in root.Get<WidgetComponent>().Children)
            {
                if (!WidgetTree.IsVisible(w) || !w.Has<WidgetPanelComponent>() || !w.Has<WidgetLayoutComponent>()) continue;
                var r = Rect(w);
                Report.Info($"{id} {w.Get<WidgetComponent>().Name} {r}");
                if (r.Y > 360f || r.Y + r.W < 252f) continue;
                if (r.X + r.Z / 2f < 640f) left = MathF.Max(left, r.X + r.Z); else right = MathF.Min(right, r.X);
            }
            Report.Check($"{id}.free", right - left > 220f, $"{left} to {right}");

            // It opens without changes, one is found, and Ctrl+Z takes it back.
            var undo = edits();
            bool clean = !undo.CanUndo && !undo.Changed;
            var fields = Shown(root).Where(w => typed.Length > 0 ? w.Has<WidgetTextInputComponent>() && w.Get<WidgetTextInputComponent>().Action == action : w.Has<WidgetClickActionComponent>() && w.Get<WidgetClickActionComponent>().Action == action).ToList();
            // The first row of the motion table is the speed of the test, which is no value of the character.
            var field = typed.Length > 0 ? fields.ElementAtOrDefault(1) : fields.FirstOrDefault();
            if (field.IsAlive() && typed.Length > 0) { var submitted = new WidgetTextSubmittedEvent(field, action, typed); EventBus.Send(ref submitted); }
            else if (field.IsAlive()) { var clicked = new WidgetClickedEvent(field, action); EventBus.Send(ref clicked); }
            for (int i = 0; i < 12; i++) { Input.SetFramebufferSize(size, size); yield return null; }
            bool changed = undo.CanUndo && undo.Changed;
            bool stays = !screens.Leave("EditorSelector");
            Input.InjectKey(Key.ControlLeft, true);
            Input.InjectKey(Key.Z, true);
            yield return null;
            yield return null;
            Input.InjectKey(Key.Z, false);
            Input.InjectKey(Key.ControlLeft, false);
            for (int i = 0; i < 12; i++) yield return null;
            bool undone = !undo.CanUndo && !undo.Changed;
            undo.Redo();
            bool again = undo.Changed;
            undo.Undo();
            Report.Check($"{id}.undo", clean && changed && stays && undone && again && !undo.CanUndo && !undo.Changed, $"clean {clean}, button {field.IsAlive()}, changed {changed}, asks {stays}, undone {undone}, again {again}, left {undo.CanUndo} {undo.Changed}");

            if (id == "ProceduralEditor")
                foreach (var step in SaveMotion(field, action)) yield return step;

            if (lists.Length > 0)
                foreach (var step in SwitchFile(id, root, undo, action, typed, lists)) yield return step;
        }
        Input.SetFramebufferSize(before, before);
    }

    /// <summary>With an edit that isn't saved, loading something else is held back once and then goes through.</summary>
    private static IEnumerable<object?> SwitchFile(string id, Entity root, EditorUndo undo, string action, string typed, string lists)
    {
        if (typed.Length > 0)
        {
            var field = Shown(root).Where(w => w.Has<WidgetTextInputComponent>() && w.Get<WidgetTextInputComponent>().Action == action).ElementAt(1);
            var submitted = new WidgetTextSubmittedEvent(field, action, "0.66");
            EventBus.Send(ref submitted);
        }
        else Click(Buttons(root, action).First(), action);
        for (int i = 0; i < 12; i++) yield return null;
        bool edited = undo.Changed, held = false;
        int picked = -1;
        // The creature that opens in Creature Parts is the second one, in the others it is the first.
        int other = id == "CreatureParts" ? -1 : 0;

        for (int pick = 0; pick < 2; pick++)
        {
            string list = lists.Split(' ').First(l => Buttons(root, l).Any());
            Click(Buttons(root, list).First(), list);
            for (int i = 0; i < 4; i++) yield return null;
            if (list.EndsWith("-dropdown", StringComparison.Ordinal))
            {
                string choose = list[..list.IndexOf(':')] + ":menu-pick";
                var rows = Buttons(root, choose).ToList();
                var row = rows.FirstOrDefault(r => picked >= 0 ? r.Get<ListRowComponent>().Index == picked : r.Has<ListRowComponent>() && r.Get<ListRowComponent>().Index > other);
                if (!row.IsAlive()) break;
                picked = row.Get<ListRowComponent>().Index;
                Click(row, choose);
                for (int i = 0; i < 4; i++) yield return null;
            }
            if (pick == 0)
                held = undo.Changed && Shown(root).Any(w => w.Get<WidgetComponent>().Name == "StatusLabel" && w.Get<WidgetTextComponent>().Text?.Contains("unsaved changes") == true);
        }
        for (int i = 0; i < 12; i++) yield return null;
        Report.Check($"{id}.switch", edited && held && !undo.Changed, $"edited {edited}, held {held}, picked {picked}, still unsaved {undo.Changed}");
    }

    private static IEnumerable<Entity> Buttons(Entity root, string action)
        => Shown(root).Where(w => w.Has<WidgetClickActionComponent>() && w.Get<WidgetClickActionComponent>().Action == action);

    private static void Click(Entity button, string action)
    {
        var clicked = new WidgetClickedEvent(button, action);
        EventBus.Send(ref clicked);
    }

    /// <summary>Ctrl+S puts a tuned value in the character's file, and the next character has it.</summary>
    private static IEnumerable<object?> SaveMotion(Entity field, string action)
    {
        var editor = Sys<ProceduralEditorSystem>();
        string source = EntityComponentAuthoring.FindEntityFile(Asswipe.Shared.Animation.PoseAuthoring.ResolveSourcePrototypesDirectory(), ProceduralEditorSystem.DefaultPrototype)!;
        string copy = Path.Combine("Assets", "Prototypes", "Entities", Path.GetFileName(source));
        var files = new[] { source, copy }.Where(File.Exists).ToDictionary(f => f, File.ReadAllText);
        try
        {
            editor.Handle(action, field, "0.77");
            Input.InjectKey(Key.ControlLeft, true);
            Input.InjectKey(Key.S, true);
            yield return null;
            yield return null;
            Input.InjectKey(Key.S, false);
            Input.InjectKey(Key.ControlLeft, false);
            for (int i = 0; i < 3; i++) yield return null;
            string now = File.ReadAllText(source);
            var next = Sys<PrototypeManager>().SpawnFromPrototype(ProceduralEditorSystem.DefaultPrototype);
            float value = next.Get<Asswipe.Shared.Components.Animation.ProceduralMotionConfigComponent>().VaultSpeedRetention;
            editor.DespawnEntity(next);
            Report.Check("motion.saved", now.Contains("vaultSpeedRetention: 0.77") && value == 0.77f && !editor.Edits.Changed, $"next has {value}");
            Report.Check("motion.rest", files[source].Split('\n').All(line => now.Contains(line)), "a line of the file is gone");
        }
        finally
        {
            foreach (var (file, text) in files) File.WriteAllText(file, text);
        }
    }
}
