namespace Asswipe.Client.Systems.Editor;

/// <summary>
/// The editor's drop-downs: the pose, entity prototype, bone and weapon buttons all open the same list. Clicking the button
/// opens a list of every choice (the current one highlighted, the wheel scrolls it); clicking a row picks it. Only one list
/// is open at a time. The &lt; and &gt; arrows beside each button still step through the same list.
/// </summary>
public sealed partial class AnimationEditorSystem
{
    private EditorDropdowns _drops = null!;
    private EditorDropdown _targetDrop = null!, _poseDrop = null!, _protoDrop = null!, _boneDrop = null!, _weaponDrop = null!;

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
        if (_drops != null) return;
        _drops = new EditorDropdowns(Proto, "AnimEditorDropRow", SetText);
        _poseDrop = _drops.Add("pose", "PoseDropdown", () => _poseIds, () => _poseIndex, i => { _poseIndex = i; LoadPose(_poseIds[i]); });
        _protoDrop = _drops.Add("proto", "ProtoDropdown", () => _protoIds, () => _protoIndex, i => LoadPrototype(_protoIds[i]));
        _boneDrop = _drops.Add("bone", "BoneDropdown", () => _boneNames, () => _boneIndex, i => _boneIndex = i);
        _targetDrop = _drops.Add("strike-target", "StrikeTargetDropdown", () => _targetOptions,
            () => Math.Max(0, _targetOptions.IndexOf(_strikeTarget)),
            i => _strikeTarget = i == 0 ? string.Empty : _targetOptions[i]);
        _weaponDrop = _drops.Add("weapon", "WeaponDropdown", () => _weaponIds, () => _weaponIndex, i => SetWeapon(_weaponIds[i]));
    }

    private void AttachDropdowns(Entity root)
    {
        BuildDropdowns();
        _drops.Attach(root);
    }

    private void DetachDropdowns() => _drops?.Detach();

    /// <summary>Opens or closes a drop-down (anim:*-dropdown), scrolled so the current choice is in view; the others close.</summary>
    private void ToggleDropdown(EditorDropdown d) => _drops.Toggle(d);

    /// <summary>A row was clicked (anim:drop-pick): pick that choice in the row's drop-down and close the list.</summary>
    private void PickFromDropdown(Entity widget)
    {
        if (_drops.PickFromRow(widget)) _uiDirty = true;
    }

    private void SyncDropdowns() => _drops?.Sync();

    private static string DropdownArrow(EditorDropdown d) => EditorDropdowns.Arrow(d);

    /// <summary>The pose button's text: the picked pose and an arrow showing whether the list is open.</summary>
    private string PoseButtonText() =>
        (_poseIndex >= 0 && _poseIndex < _poseIds.Count ? _poseIds[_poseIndex] : "(no poses)") + DropdownArrow(_poseDrop);
}
