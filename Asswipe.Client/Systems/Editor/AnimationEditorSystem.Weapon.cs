using Arch.Core.Extensions;
using Asswipe.Client.Systems.Combat;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Combat;

namespace Asswipe.Client.Systems.Editor;

/// <summary>
/// The weapon button: pick a weapon (or none) to show in the previewed character's hand while posing. The preview gets just
/// that weapon in its preview, so HeldWeaponViewSystem puts it at the hand's grip socket as in game. The preview's own
/// IK chains are cleared for editing, so the hand chains' grip sockets are kept in <see cref="HolsterSystem.EditorSockets"/>.
/// The pick stays when another prototype is loaded.
/// </summary>
public sealed partial class AnimationEditorSystem
{
    /// <summary>The first entry of the weapon list: nothing in hand.</summary>
    public const string NoWeapon = "(none)";

    [Dependency] private HeldWeaponViewSystem _heldView = default!;

    private readonly List<string> _weaponIds = new() { NoWeapon };
    private int _weaponIndex;
    private string _weaponId = string.Empty;
    private Entity _weaponLabel = Entity.Null;
    private readonly List<(Entity Rig, string Hand)> _sockets = new();

    /// <summary>The weapon shown in the preview's hand (empty = none).</summary>
    public string WeaponId => _weaponId;
    /// <summary>Weapon list entries in the order the drop-down lists them, "(none)" first (tests, debug).</summary>
    public IReadOnlyList<string> WeaponIds => _weaponIds;
    /// <summary>The entities drawing the preview's weapon (one per box part, or the one model).</summary>
    public IReadOnlyList<Entity> WeaponParts => _heldView.Drawn(_preview, 0);

    private void RefreshWeapons()
    {
        _weaponIds.Clear();
        _weaponIds.Add(NoWeapon);
        var found = new List<string>();
        foreach (var w in Proto.EnumeratePrototypes<CombatWeaponPrototype>())
            if (Proto.TryIndex<WeaponDefinitionPrototype>(w.ID) != null) found.Add(w.ID);
        found.Sort(StringComparer.OrdinalIgnoreCase);
        _weaponIds.AddRange(found);
        _weaponIndex = Math.Max(0, _weaponIds.IndexOf(_weaponId));
    }

    /// <summary>Puts <paramref name="id"/> (a combat weapon with a model; empty or "(none)" for nothing) in the preview's hand.</summary>
    public bool SetWeapon(string id)
    {
        if (string.IsNullOrEmpty(id) || id == NoWeapon) id = string.Empty;
        else if (!_weaponIds.Contains(id)) { SetStatus($"No weapon '{id}' with a model."); return false; }
        _weaponId = id;
        _weaponIndex = id.Length == 0 ? 0 : _weaponIds.IndexOf(id);
        EquipPreview();
        SetStatus(id.Length == 0 ? "No weapon in hand." : $"Holding {id}.");
        _uiDirty = true;
        return true;
    }

    private void StepWeapon(int dir)
    {
        if (_weaponIds.Count == 0) return;
        _weaponIndex = (_weaponIndex + dir + _weaponIds.Count) % _weaponIds.Count;
        SetWeapon(_weaponIds[_weaponIndex]);
    }

    /// <summary>Gives the preview only the picked weapon, drawn (a shield goes in the off hand), and keeps its grip sockets.</summary>
    private void EquipPreview()
    {
        if (!SkeletonHierarchy.IsAlive(_preview)) return;
        if (!_preview.Has<NaturalWeaponsComponent>()) AddComponent(_preview, new NaturalWeaponsComponent());
        if (!_preview.Has<WeaponPreviewComponent>()) AddComponent(_preview, new WeaponPreviewComponent { Item = Entity.Null });
        var old = _preview.Get<WeaponPreviewComponent>().Item;
        if (SkeletonHierarchy.IsAlive(old)) DespawnEntity(old);
        _preview.Get<WeaponPreviewComponent>().Item = Entity.Null;
        _preview.Get<NaturalWeaponsComponent>().Offhand = default;
        var weapon = _weaponId.Length > 0 ? Proto.TryIndex<CombatWeaponPrototype>(_weaponId) : null;
        if (weapon != null)
        {
            if (weapon.Kind == WeaponKind.Shield) _preview.Get<NaturalWeaponsComponent>().Offhand = weapon.ID;
            else
            {
                var item = SpawnEntity();
                AddComponent(item, new WeaponItemComponent { Weapon = weapon.ID, Ammo = 1 });
                _preview.Get<WeaponPreviewComponent>().Item = item;
            }
        }


        ClearSockets();
        foreach (var c in _authoredChains)
            if (c.HasEffectorSocket && c.EndEffectorBone is "hand.R" or "hand.L")
            {
                HolsterSystem.EditorSockets[(_preview, c.EndEffectorBone)] = c;
                _sockets.Add((_preview, c.EndEffectorBone));
            }
    }

    private void ClearSockets()
    {
        foreach (var k in _sockets) HolsterSystem.EditorSockets.Remove(k);
        _sockets.Clear();
    }
}
