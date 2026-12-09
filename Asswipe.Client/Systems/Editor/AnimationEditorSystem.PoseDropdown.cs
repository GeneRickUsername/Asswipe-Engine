using Arch.Core.Extensions;
using Asswipe.Client.Engine;
using Asswipe.Shared.Components.UI;

namespace Asswipe.Client.Systems.Editor;

/// <summary>
/// The pose picker's drop-down: clicking the pose name opens a list of every saved pose under it (alphabetical, the current
/// one highlighted, the wheel scrolls it); clicking a row picks that pose and loads it as the base pose. The &lt; and &gt;
/// arrows still step through the same list.
/// </summary>
public sealed partial class AnimationEditorSystem
{
    /// <summary>Rows the drop-down shows at once (the wheel scrolls through the rest).</summary>
    private const int PoseDropdownRows = 8;

    private Entity _poseDropdown = Entity.Null;
    private readonly List<Entity> _poseDropdownRows = new();
    private bool _poseDropdownOpen;
    private int _poseDropdownScroll;

    /// <summary>True while the pose drop-down is open (tests, debug).</summary>
    public bool PoseDropdownOpen => _poseDropdownOpen;
    /// <summary>Pose ids in the order the drop-down lists them (tests, debug).</summary>
    public IReadOnlyList<string> PoseIds => _poseIds;

    private void AttachPoseDropdown(Entity root)
    {
        _poseDropdown = Proto.FindWidget(root, "PoseDropdown");
        _poseDropdownRows.Clear();
        _poseDropdownOpen = false;
        _poseDropdownScroll = 0;
    }

    private void DetachPoseDropdown()
    {
        _poseDropdown = Entity.Null;
        _poseDropdownRows.Clear();
        _poseDropdownOpen = false;
    }

    /// <summary>Opens or closes the drop-down (anim:pose-dropdown), scrolled so the current pose is in view.</summary>
    private void TogglePoseDropdown()
    {
        _poseDropdownOpen = !_poseDropdownOpen && _poseIds.Count > 0;
        if (_poseDropdownOpen && _poseIndex >= 0)
            _poseDropdownScroll = Math.Clamp(_poseIndex - PoseDropdownRows / 2, 0, Math.Max(0, _poseIds.Count - PoseDropdownRows));
    }

    /// <summary>A row was clicked (anim:pose-pick): pick that pose, load it as the base pose and close the list.</summary>
    private void PickPoseFromDropdown(Entity widget)
    {
        if (!widget.IsAlive() || !widget.Has<ListRowComponent>()) return;
        int index = widget.Get<ListRowComponent>().Index;
        if (index < 0 || index >= _poseIds.Count) return;
        _poseIndex = index;
        _poseDropdownOpen = false;
        LoadPose(_poseIds[index]);
        _uiDirty = true;
    }

    /// <summary>Shows the open list (pooled rows; the window of <see cref="PoseDropdownRows"/> the wheel scrolls).</summary>
    private void SyncPoseDropdown()
    {
        if (!_poseDropdown.IsAlive()) return;
        _poseDropdown.Get<WidgetComponent>().Visible = _poseDropdownOpen;
        if (!_poseDropdownOpen) return;

        int maxScroll = Math.Max(0, _poseIds.Count - PoseDropdownRows);
        float wheel = Input.ScrollDelta.Y;
        if (wheel != 0f && _poseDropdown.Has<WidgetRectComponent>() && _poseDropdown.Get<WidgetRectComponent>().Contains(Input.MousePosition))
            _poseDropdownScroll -= (int)MathF.Round(wheel);
        _poseDropdownScroll = Math.Clamp(_poseDropdownScroll, 0, maxScroll);

        int shown = Math.Min(PoseDropdownRows, _poseIds.Count);
        while (_poseDropdownRows.Count < shown)
        {
            Entity row = Proto.SpawnWidget("AnimEditorPoseRow", parent: _poseDropdown);
            if (row == Entity.Null) break;
            _poseDropdownRows.Add(row);
        }

        for (int i = 0; i < _poseDropdownRows.Count; i++)
        {
            Entity row = _poseDropdownRows[i];
            if (!row.IsAlive()) continue;
            int index = _poseDropdownScroll + i;
            bool used = i < shown && index < _poseIds.Count;
            row.Get<WidgetComponent>().Visible = used;
            if (!used) continue;

            ref var listRow = ref row.Get<ListRowComponent>();
            listRow.Index = index;
            listRow.Key = _poseIds[index];
            listRow.Selected = index == _poseIndex;
            if (row.Has<WidgetStateColorsComponent>())
                row.Get<WidgetStateColorsComponent>().Normal = listRow.Selected ? RowSelected : RowNormal;
            SetText(Proto.FindWidget(row, "PoseCell"), _poseIds[index]);
        }
    }

    /// <summary>The pose button's text: the picked pose and an arrow showing whether the list is open.</summary>
    private string PoseButtonText() =>
        (_poseIndex >= 0 && _poseIndex < _poseIds.Count ? _poseIds[_poseIndex] : "(no poses)") + (_poseDropdownOpen ? "   ^" : "   v");
}
