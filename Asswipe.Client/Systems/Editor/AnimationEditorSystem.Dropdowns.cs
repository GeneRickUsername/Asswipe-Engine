using Arch.Core.Extensions;
using Asswipe.Client.Engine;
using Asswipe.Shared.Components.UI;

namespace Asswipe.Client.Systems.Editor;

/// <summary>
/// The editor's drop-downs: the pose, entity prototype, bone and weapon buttons all open the same list. Clicking the button
/// opens a list of every choice (the current one highlighted, the wheel scrolls it); clicking a row picks it. Only one list
/// is open at a time. The &lt; and &gt; arrows beside each button still step through the same list.
/// </summary>
public sealed partial class AnimationEditorSystem
{
    /// <summary>Rows a drop-down shows at once (the wheel scrolls through the rest).</summary>
    private const int DropdownRows = 8;

    /// <summary>One drop-down list: its pooled rows, scroll and where its choices come from.</summary>
    private sealed class Dropdown
    {
        public string Id = string.Empty;
        public string WidgetName = string.Empty;
        public Entity List = Entity.Null;
        public readonly List<Entity> Rows = new();
        public bool Open;
        public int Scroll;
        public Func<IReadOnlyList<string>> Items = () => Array.Empty<string>();
        public Func<int> Selected = () => -1;
        public Action<int> Pick = _ => { };
    }

    private readonly List<Dropdown> _dropdowns = new();
    private Dropdown _poseDrop = null!, _protoDrop = null!, _boneDrop = null!, _weaponDrop = null!;

    /// <summary>True while the pose drop-down is open (tests, debug).</summary>
    public bool PoseDropdownOpen => _poseDrop?.Open ?? false;
    /// <summary>True while the entity prototype drop-down is open (tests, debug).</summary>
    public bool ProtoDropdownOpen => _protoDrop?.Open ?? false;
    /// <summary>True while the bone drop-down is open (tests, debug).</summary>
    public bool BoneDropdownOpen => _boneDrop?.Open ?? false;
    /// <summary>True while the weapon drop-down is open (tests, debug).</summary>
    public bool WeaponDropdownOpen => _weaponDrop?.Open ?? false;
    /// <summary>Pose ids in the order the drop-down lists them (tests, debug).</summary>
    public IReadOnlyList<string> PoseIds => _poseIds;

    private void BuildDropdowns()
    {
        if (_dropdowns.Count > 0) return;
        _poseDrop = new Dropdown
        {
            Id = "pose", WidgetName = "PoseDropdown",
            Items = () => _poseIds, Selected = () => _poseIndex,
            Pick = i => { _poseIndex = i; LoadPose(_poseIds[i]); }
        };
        _protoDrop = new Dropdown
        {
            Id = "proto", WidgetName = "ProtoDropdown",
            Items = () => _protoIds, Selected = () => _protoIndex,
            Pick = i => LoadPrototype(_protoIds[i])
        };
        _boneDrop = new Dropdown
        {
            Id = "bone", WidgetName = "BoneDropdown",
            Items = () => _boneNames, Selected = () => _boneIndex,
            Pick = i => _boneIndex = i
        };
        _weaponDrop = new Dropdown
        {
            Id = "weapon", WidgetName = "WeaponDropdown",
            Items = () => _weaponIds, Selected = () => _weaponIndex,
            Pick = i => SetWeapon(_weaponIds[i])
        };
        _dropdowns.AddRange(new[] { _poseDrop, _protoDrop, _boneDrop, _weaponDrop });
    }

    private void AttachDropdowns(Entity root)
    {
        BuildDropdowns();
        foreach (var d in _dropdowns)
        {
            d.List = Proto.FindWidget(root, d.WidgetName);
            d.Rows.Clear();
            d.Open = false;
            d.Scroll = 0;
        }
    }

    private void DetachDropdowns()
    {
        foreach (var d in _dropdowns)
        {
            d.List = Entity.Null;
            d.Rows.Clear();
            d.Open = false;
        }
    }

    /// <summary>Opens or closes a drop-down (anim:*-dropdown), scrolled so the current choice is in view; the others close.</summary>
    private void ToggleDropdown(Dropdown d)
    {
        var items = d.Items();
        bool open = !d.Open && items.Count > 0;
        foreach (var other in _dropdowns) other.Open = false;
        d.Open = open;
        int current = d.Selected();
        if (open && current >= 0)
            d.Scroll = Math.Clamp(current - DropdownRows / 2, 0, Math.Max(0, items.Count - DropdownRows));
    }

    /// <summary>A row was clicked (anim:drop-pick): pick that choice in the row's drop-down and close the list.</summary>
    private void PickFromDropdown(Entity widget)
    {
        if (!widget.IsAlive() || !widget.Has<ListRowComponent>()) return;
        var row = widget.Get<ListRowComponent>();
        var d = _dropdowns.Find(x => x.Id == row.List);
        if (d == null || row.Index < 0 || row.Index >= d.Items().Count) return;
        d.Open = false;
        d.Pick(row.Index);
        _uiDirty = true;
    }

    private void SyncDropdowns()
    {
        foreach (var d in _dropdowns) SyncDropdown(d);
    }

    /// <summary>Shows an open list (pooled rows; the window of <see cref="DropdownRows"/> the wheel scrolls).</summary>
    private void SyncDropdown(Dropdown d)
    {
        if (!d.List.IsAlive()) return;
        d.List.Get<WidgetComponent>().Visible = d.Open;
        if (!d.Open) return;

        var items = d.Items();
        int maxScroll = Math.Max(0, items.Count - DropdownRows);
        float wheel = Input.ScrollDelta.Y;
        if (wheel != 0f && d.List.Has<WidgetRectComponent>() && d.List.Get<WidgetRectComponent>().Contains(Input.MousePosition))
            d.Scroll -= (int)MathF.Round(wheel);
        d.Scroll = Math.Clamp(d.Scroll, 0, maxScroll);

        int shown = Math.Min(DropdownRows, items.Count);
        while (d.Rows.Count < shown)
        {
            Entity row = Proto.SpawnWidget("AnimEditorDropRow", parent: d.List);
            if (row == Entity.Null) break;
            d.Rows.Add(row);
        }

        int selected = d.Selected();
        for (int i = 0; i < d.Rows.Count; i++)
        {
            Entity row = d.Rows[i];
            if (!row.IsAlive()) continue;
            int index = d.Scroll + i;
            bool used = i < shown && index < items.Count;
            row.Get<WidgetComponent>().Visible = used;
            if (!used) continue;

            ref var listRow = ref row.Get<ListRowComponent>();
            listRow.List = d.Id;
            listRow.Index = index;
            listRow.Key = items[index];
            listRow.Selected = index == selected;
            if (row.Has<WidgetStateColorsComponent>())
                row.Get<WidgetStateColorsComponent>().Normal = listRow.Selected ? RowSelected : RowNormal;
            SetText(Proto.FindWidget(row, "DropCell"), items[index]);
        }
    }

    private static string DropdownArrow(Dropdown d) => d.Open ? "   ^" : "   v";

    /// <summary>The pose button's text: the picked pose and an arrow showing whether the list is open.</summary>
    private string PoseButtonText() =>
        (_poseIndex >= 0 && _poseIndex < _poseIds.Count ? _poseIds[_poseIndex] : "(no poses)") + DropdownArrow(_poseDrop);
}
