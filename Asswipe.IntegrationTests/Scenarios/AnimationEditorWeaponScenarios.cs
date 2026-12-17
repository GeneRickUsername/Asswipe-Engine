using System.Collections;
using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.Combat;
using Asswipe.Client.Systems.Editor;
using Asswipe.Client.Systems.UI.Screens;

namespace Asswipe.IntegrationTests.Scenarios;

/// <summary>
/// The Animation Editor's weapon button and drop-downs: the weapon list, the sword shown in the preview's hand, and the
/// entity prototype and bone buttons opening lists that pick like the pose drop-down. Every check prints a RESULT line.
/// </summary>
public static class AnimationEditorWeaponScenarios
{
    static T Sys<T>() where T : class => ScenarioApp.Sys<T>();

    static IEnumerator Frames(int n) { for (int i = 0; i < n; i++) yield return null; }

    public static IEnumerator Run()
    {
        yield return Frames(5);
        bool shown = Sys<UiScreenSystem>().Show(AnimationEditorSystem.ScreenId);
        Report.Check("editor", shown);
        if (!shown) yield break;
        yield return Frames(60);

        var ed = Sys<AnimationEditorSystem>();
        Report.Check("weapons.listed", ed.WeaponIds.Count > 1 && ed.WeaponIds[0] == AnimationEditorSystem.NoWeapon && ed.WeaponIds.Contains("Sword"), string.Join(",", ed.WeaponIds));
        Report.Check("weapons.none-at-start", ed.WeaponId.Length == 0 && ed.WeaponParts.Count == 0);

        // The weapon button's drop-down opens, lists, and picks the sword into the hand.
        ed.Handle("anim:weapon-dropdown");
        yield return Frames(3);
        Report.Check("weapon.dropdown-open", ed.WeaponDropdownOpen && !ed.PoseDropdownOpen);
        ed.SetWeapon("Sword");
        yield return Frames(30);
        var placed = Sys<HeldWeaponViewSystem>().Placed(ed.PreviewEntity);
        Report.Check("sword.in-hand", placed.Any(p => p.Weapon == "Sword" && p.Where == HeldWeaponViewSystem.Where.InHand), string.Join(", ", placed.Select(p => $"{p.Weapon}:{p.Where}")));
        Report.Check("sword.entity", ed.WeaponParts.Count > 0 && ed.WeaponParts.All(e => e.IsAlive()));

        // Prototype and bone buttons open exactly one list at a time.
        ed.Handle("anim:proto-dropdown");
        Report.Check("proto.dropdown-open", ed.ProtoDropdownOpen && !ed.WeaponDropdownOpen);
        ed.Handle("anim:bone-dropdown");
        Report.Check("bone.dropdown-open", ed.BoneDropdownOpen && !ed.ProtoDropdownOpen);
        ed.Handle("anim:bone-dropdown");
        Report.Check("bone.dropdown-closed", !ed.BoneDropdownOpen);

        // The pick survives loading another prototype.
        string before = ed.PreviewEntity.IsAlive() ? "ok" : "dead";
        ed.Handle("anim:proto-next");
        yield return Frames(60);
        Report.Check("sword.kept-on-reload", ed.WeaponId == "Sword" && before == "ok");

        ed.SetWeapon(AnimationEditorSystem.NoWeapon);
        yield return Frames(30);
        Report.Check("weapon.none", ed.WeaponId.Length == 0 && ed.WeaponParts.Count == 0);

    }
}
