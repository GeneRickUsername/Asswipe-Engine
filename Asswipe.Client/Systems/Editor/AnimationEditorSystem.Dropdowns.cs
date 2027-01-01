namespace Asswipe.Client.Systems.Editor;

/// <summary>
/// The editor's searchable lists (<see cref="EditorDropdowns"/>): poses, entity prototypes, bones, weapons and the pose's bone overrides.
/// </summary>
public sealed partial class AnimationEditorSystem
{
    private EditorDropdowns _drops = null!;
    private EditorDropdown _poseDrop = null!, _protoDrop = null!, _boneDrop = null!, _weaponDrop = null!, _overrideDrop = null!;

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
        _drops = new EditorDropdowns(Proto, _interaction, "anim");
        _poseDrop = _drops.Add("pose", "PoseLabel", () => _poseIds, () => _poseIndex, i => _leaveGuard.Switch(Edits.Changed, _poseIds[i], SetStatus, LoadPoseById));
        _protoDrop = _drops.Add("proto", "ProtoLabel", () => _protoIds, () => _protoIndex, i => _leaveGuard.Switch(Edits.Changed, _protoIds[i], SetStatus, LoadPrototype));
        _boneDrop = _drops.Add("bone", "BoneLabel", () => _boneNames, () => _boneIndex, i => _boneIndex = i);
        _weaponDrop = _drops.Add("weapon", "WeaponLabel", () => _weaponIds, () => _weaponIndex, i => SetWeapon(_weaponIds[i]));
        _overrideDrop = _drops.Add("override", "OverridePick", () => _overrides.Select(o => o.Bone).ToList(), () => _selectedOverride, SelectOverride);
    }

    private void AttachDropdowns(Entity root)
    {
        BuildDropdowns();
        _drops.Attach(root);
    }

    private void DetachDropdowns() => _drops?.Detach();

    private void SyncDropdowns() => _drops?.Sync();

    /// <summary>The pose button's text: the picked pose.</summary>
    private string PoseButtonText() =>
        (_poseIndex >= 0 && _poseIndex < _poseIds.Count ? _poseIds[_poseIndex] : "(no poses)");
}
