using System.Numerics;
using Arch.Core.Extensions;
using Silk.NET.Maths;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Combat;

namespace Asswipe.Client.Systems.Combat;

/// <summary>
/// Where a wielded weapon is in the world this frame: its blade as a segment from the grip socket to the tip
/// (<see cref="TryBladeSegment"/>), its hit shapes (<see cref="HitShapesOf"/>) and the normal of a blade at a hit
/// (<see cref="BladeNormal"/>). Read from the drawn model (HeldWeaponViewSystem) and the weapon's own sockets, rails and hit
/// shapes (<see cref="WeaponDefinitionPrototype"/>); combat, the defence pose and the debug overlay ask it.
/// </summary>
public sealed class BladeGeometrySystem : EntitySystem
{
    /// <summary>Fallback blade radius (m) when a weapon has no cutting edge or block rail to size it, and the least radius used.</summary>
    private const float FallbackRadius = 0.04f, MinRadius = 0.02f;

    [Dependency] private HeldWeaponViewSystem _heldWeapons = default!;
    [Dependency] private HolsterSystem _holsters = default!;

    // Grip-to-tip vector in the socket frame, independent of the last rendered placement.
    public bool TryGripBlade(Entity rig, out string hand, out Vector3 blade)
    {
        hand = string.Empty;
        blade = default;
        if (!rig.Has<NaturalWeaponsComponent>()) return false;
        var weapons = new WeaponView(rig);
        int slot = _holsters.HeldSlot(rig);
        if (slot < 0 || slot >= weapons.Count || weapons.ThrownAt(slot) || weapons.IdAt(slot) is not { } id) return false;
        var def = Proto.TryIndex<WeaponDefinitionPrototype>(id);
        if (def?.MeleeTip() is not { } tip) return false;
        var grip = def.FindSocket(WeaponSocketKind.Grip);
        Quaternion rotation = grip?.Rotation.LengthSquared() > 1e-8f ? Quaternion.Normalize(grip.Rotation) : Quaternion.Identity;
        blade = Vector3.Transform(tip - (grip?.Position ?? Vector3.Zero), Quaternion.Inverse(rotation));
        if (NaturalWeaponsComponent.WieldsLeft(rig)) blade = HeldWeaponViewSystem.FlipX(blade);
        hand = NaturalWeaponsComponent.HandBoneOf(rig, def.HandBone);
        return blade.LengthSquared() > 1e-8f;
    }

    /// <summary>The normal of a blade (grip to tip) at a hit by a blow travelling along <paramref name="blow"/>: the part of the
    /// way back the blow came that is square to the blade, so the weapon that struck it is thrown off its flat.</summary>
    public static Vector3 BladeNormal(Vector3 blade, Vector3 blow)
    {
        Vector3 axis = blade.LengthSquared() > 1e-8f ? Vector3.Normalize(blade) : Vector3.UnitY;
        Vector3 back = -blow;
        Vector3 n = back - axis * Vector3.Dot(back, axis);
        return n.LengthSquared() > 1e-6f ? Vector3.Normalize(n) : (back.LengthSquared() > 1e-8f ? Vector3.Normalize(back) : Vector3.UnitZ);
    }

    /// <summary>
    /// The wielded weapon's blade in the world, where it was drawn this frame: from the grip socket to the tip (the Edge
    /// socket), with the radius of its block rails (a capsule). False for bare hands, holstered weapons and anything with no
    /// melee tip.
    /// </summary>
    public bool TryBladeSegment(Entity e, out Vector3D<double> grip, out Vector3D<double> tip, out float radius, out bool left)
    {
        grip = tip = default; radius = FallbackRadius; left = false;
        foreach (var p in _heldWeapons.Placed(e))
        {
            if (p.Where != HeldWeaponViewSystem.Where.InHand) continue;
            var def = Proto.TryIndex<WeaponDefinitionPrototype>(p.Weapon);
            if (def?.MeleeTip() is not { } end) continue;
            Vector3 g = def.FindSocket(WeaponSocketKind.Grip)?.Position ?? Vector3.Zero;
            grip = p.ToWorld(g);
            tip = p.ToWorld(end);
            // The weapon's own hit shape (its cutting edge) sets the radius; without one, the largest block rail.
            var edge = def.HitShapes.FirstOrDefault(h => !h.IsPoint);
            if (edge != null) radius = MathF.Max(MinRadius, edge.Radius);
            else if (def.BlockRails.Count > 0) radius = MathF.Max(MinRadius, def.BlockRails.Max(r => r.Radius));
            left = string.Equals(NaturalWeaponsComponent.HandBoneOf(e, def.HandBone), NaturalWeaponsComponent.DefaultLeftBone, StringComparison.Ordinal);
            return (tip - grip).LengthSquared > 1e-4;
        }
        return false;
    }

    /// <summary>One hit shape of the drawn weapon in the world: a sphere (A == B) or a capsule from A to B.</summary>
    public readonly record struct WorldHitShape(string Name, Vector3 A, Vector3 B, float Radius, DamageType Damage, bool Left);

    /// <summary>
    /// The wielded weapon's hit shapes (<see cref="WeaponDefinitionPrototype.HitShapes"/>) where the weapon is drawn this
    /// frame. Empty for bare hands, holstered weapons and weapons without hit shapes.
    /// </summary>
    public List<WorldHitShape> HitShapesOf(Entity e)
    {
        var shapes = new List<WorldHitShape>();
        foreach (var p in _heldWeapons.Placed(e))
        {
            if (p.Where != HeldWeaponViewSystem.Where.InHand) continue;
            var def = Proto.TryIndex<WeaponDefinitionPrototype>(p.Weapon);
            if (def == null || def.HitShapes.Count == 0) continue;
            bool left = string.Equals(NaturalWeaponsComponent.HandBoneOf(e, def.HandBone), NaturalWeaponsComponent.DefaultLeftBone, StringComparison.Ordinal);
            foreach (var h in def.HitShapes)
            {
                if (def.FindSocket(h.From) is not { } from) continue;
                var a = p.ToWorld(from.Position).ToFloat();
                var b = a;
                if (!h.IsPoint)
                {
                    if (def.FindSocket(h.To) is not { } to) continue;
                    b = p.ToWorld(to.Position).ToFloat();
                }
                shapes.Add(new WorldHitShape(h.Name, a, b, h.Radius, h.Damage, left));
            }
            break;
        }
        return shapes;
    }
}
