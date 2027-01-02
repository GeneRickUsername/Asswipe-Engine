using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Engine;
using Asswipe.Client.Engine.Actions;
using Asswipe.Client.Systems.Audio;
using Asswipe.Client.Systems.Combat;
using Asswipe.Client.Systems.Editor;
using Asswipe.Client.Systems.Hands;
using Asswipe.Client.Systems.Inventory;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Inventory;
using Asswipe.Shared.Components.Weapons;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Hands;
using Asswipe.Shared.Items;
using Asswipe.Shared.Prototypes.Combat;
using Asswipe.Shared.Weapons;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Weapons.Handling;

/// <summary>
/// With a gun up to the eyes (<see cref="CloseLookComponent"/>), the mouse takes hold of its parts and drags them: the slide or charging
/// handle, the hammer, the selector, the magazine or the cylinder. The gun's springs and links do the rest. It can hold the gun
/// at its support too, and a hand that still holds something when the gun goes down stays there. A click on
/// the magazine well uses what the other hand holds there (<see cref="WeaponSocketClickedEvent"/>).
/// </summary>
public sealed class WeaponPartDragSystem : EntitySystem
{
    [Dependency] private HandsSystem _hands = default!;
    [Dependency] private EntityHierarchySystem _hierarchy = default!;
    [Dependency] private AltClickSystem _clicks = default!;
    [Dependency] private WeaponRigSystem _rigs = default!;
    [Dependency] private WeaponPlacementSystem _held = default!;
    [Dependency] private SoundSystem _sound = default!;

    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -67; // before FirearmSystem moves the parts

    /// <summary>How far up the weapon has to be (0 to 1) for its parts to be taken.</summary>
    private const float Up = 0.9f;

    private readonly List<WeaponPartHandles.Handle> _handles = new();
    private WeaponPartHandles.Handle _handle;
    private float _from, _grabbed, _prevAt, _scrapeCooldown;
    private bool _hitMin, _hitMax;
    private Entity _dragger = Entity.Null;

    private static readonly QueryDescription Holders = new QueryDescription().WithAll<HeldPartComponent>();
    private readonly List<Entity> _scratch = new();

    public override void Update(float deltaTime)
    {
        if (_dragger != Entity.Null)
        {
            Drag(deltaTime);
            return;
        }
        _scratch.Clear();
        Core.World.Query(in Holders, (Entity e, ref HeldPartComponent held) => { if (held.Stays) _scratch.Add(e); });
        foreach (var e in _scratch) Stay(e, deltaTime);
        if (!InputActions.IsPressed(GameAction.Attack) || Input.IsMouseCapturedByUi) return;
        var player = _clicks.LocalPlayer();
        if (!TryGun(player, out var gun, out var def, out var origin, out var turn) || player.Has<FirearmComponent>() && player.Get<FirearmComponent>().Busy) return;
        float reach = gun.Get<CloseLookComponent>().SocketRadius;
        bool part = NearestPart(player, gun, def, origin, turn, ref reach);
        if (WeaponPlacementSystem.Mount(def) is { } mount &&
            Closer(origin + Vector3.Transform(mount.Position, turn).ToDouble(), ref reach) && ToggleBlade(player, gun)) return;
        foreach (var sock in def.Sockets)
        {
            bool isSlingSwivel = sock.Kind is WeaponSocketKind.SlingFront or WeaponSocketKind.SlingRear;
            if (sock.Kind != WeaponSocketKind.Attachment && sock.Kind != WeaponSocketKind.Muzzle && !isSlingSwivel) continue;
            if (sock.Name == "Bayonet") continue;
            string targetSocket = isSlingSwivel ? "Sling" : sock.Name;
            if (Closer(origin + Vector3.Transform(sock.Position, turn).ToDouble(), ref reach) && ToggleAttachment(player, gun, def, targetSocket)) return;
        }
        if (NearestWell(player, gun, def, origin, turn, ref reach) is { } well)
        {
            var other = InOtherHand(player, gun);
            if (other == Entity.Null) return;
            // Diegetic direct drag-to-insert: when holding a compatible magazine and the magwell is empty, grab the
            // magazine track directly so the player slides it in with the mouse instead of waiting on a canned animation.
            if (other.Has<MagazineItemComponent>() && MagazineHandlingSystem.MagazineFits(Proto, other, other.Get<MagazineItemComponent>(), def)
                && player.Has<FirearmComponent>() && !player.Get<FirearmComponent>().MagazineInserted
                && def.Mechanism is { HasCylinder: false } m && m.IndexOf(m.Magazine) is >= 0 and var magPart)
            {
                foreach (var h in Parts(player, gun, def))
                {
                    if (h.Part != magPart) continue;
                    if (player.Has<HeldPartComponent>()) LetGo(player);
                    _handle = h;
                    Still(player, def, ref origin, ref turn);
                    if (WeaponPartHandles.Along(_handle, origin, turn, out _grabbed)) Take(player);
                    return;
                }
            }
            var ev = new WeaponSocketClickedEvent(player, gun, well);
            EventBus.Raise(other, ref ev);
        }
        else if (part)
        {
            if (_handle.Part == HeldPartComponent.Support)
            {
                if (player.Has<HeldPartComponent>())
                {
                    var old = player.Get<HeldPartComponent>();
                    LetGo(player);
                    if (old.SupportName == _supportName) return;
                }
                AddComponent(player, new HeldPartComponent
                {
                    Item = gun, Part = HeldPartComponent.Support, SupportName = _supportName,
                    Where = _handle.At, Stays = true, Way = Vector3.UnitZ
                });
                return;
            }
            if (player.Has<HeldPartComponent>()) LetGo(player);
            Still(player, def, ref origin, ref turn);
            if (WeaponPartHandles.Along(_handle, origin, turn, out _grabbed)) Take(player);
        }
    }

    private bool ToggleBlade(Entity player, Entity gun)
    {
        var spare = InOtherHand(player, gun);
        var blade = WeaponPlacementSystem.MountedBlade(gun);
        if (blade == Entity.Null)
        {
            if (spare == Entity.Null || !spare.Has<BayonetComponent>() || !_hands.Unparent(player, spare)) return false;
            _hierarchy.AttachChild(gun, spare);
            return true;
        }
        if (spare != Entity.Null) return false;
        var hands = HandsSystem.SelectFree(player, blade);
        if (hands.Length == 0) return false;
        _hierarchy.DetachChild(gun, blade);
        if (!_hands.Grip(player, blade, hands)) _hierarchy.AttachChild(gun, blade);
        return true;
    }

    private bool ToggleAttachment(Entity player, Entity gun, WeaponDefinitionPrototype def, string socketName)
    {
        var spare = InOtherHand(player, gun);
        var mounted = WeaponPlacementSystem.MountedAttachment(gun, socketName);
        if (mounted == Entity.Null)
        {
            if (spare == Entity.Null || !spare.Has<WeaponAttachmentComponent>()) return false;
            var att = spare.Get<WeaponAttachmentComponent>();
            if (!string.Equals(att.Socket, socketName, StringComparison.OrdinalIgnoreCase) || !att.Fits(def.ID)) return false;
            if (!_hands.Unparent(player, spare)) return false;
            _hierarchy.AttachChild(gun, spare);
            PlayPartSound(player, "GunClick", 0.55f, 1.05f);
            return true;
        }
        if (spare != Entity.Null) return false;
        var hands = HandsSystem.SelectFree(player, mounted);
        if (hands.Length == 0) return false;
        _hierarchy.DetachChild(gun, mounted);
        if (mounted.Has<Asswipe.Shared.Components.TransformComponent>())
        {
            ref var mt = ref mounted.Get<Asswipe.Shared.Components.TransformComponent>();
            if (mt.Scale.LengthSquared() < 1e-4f) mt.Scale = Vector3.One;
        }
        if (!_hands.Grip(player, mounted, hands)) _hierarchy.AttachChild(gun, mounted);
        else PlayPartSound(player, "GunClick", 0.45f, 0.92f);
        return true;
    }

    private void Take(Entity player)
    {
        _from = _handle.Part >= 0 ? player.Get<FirearmComponent>().Mechanism!.X[_handle.Part] : 0f;
        _prevAt = _from;
        _scrapeCooldown = 0f;
        _hitMin = _from <= 0.002f;
        _hitMax = false;
        _dragger = player;
        AddComponent(player, new HeldPartComponent { Part = _handle.Part, At = _from, Where = _handle.At, Way = Vector3.Normalize(_handle.Move) });
        PlayPartSound(player, "GunClick", 0.35f, 1.15f);
    }

    private void Drag(float dt)
    {
        var player = _dragger;
        bool ours = TryGun(player, out var gun, out var def, out var origin, out var turn);
        if (!SkeletonHierarchy.IsAlive(player) || !player.Has<HeldPartComponent>())
        {
            _dragger = Entity.Null;
            return;
        }
        ref var held = ref player.Get<HeldPartComponent>();
        held.Seconds += dt;
        _scrapeCooldown = MathF.Max(0f, _scrapeCooldown - dt);
        if (ours && InputActions.IsDown(GameAction.Attack))
        {
            Still(player, def, ref origin, ref turn);
            if (!WeaponPartHandles.Along(_handle, origin, turn, out float now)) return;
            float to = _from + now - _grabbed;
            float travel = held.Part >= 0 && def.Mechanism != null ? def.Mechanism.Parts[held.Part].Travel : 0f;
            held.At = held.Part >= 0 ? Math.Clamp(to, 0f, travel) : 0f;
            held.Over = to - held.At;

            // Mechanical metal-on-metal slide friction & end-stop clacks!
            if (held.Part >= 0 && def.Mechanism is { } mech && travel > 1e-4f)
            {
                bool isMag = held.Part == mech.IndexOf(mech.Magazine);
                bool isSlide = held.Part == mech.IndexOf(mech.Handle);
                float speed = MathF.Abs(held.At - _prevAt) / MathF.Max(dt, 1e-4f);
                if (speed > 0.045f && _scrapeCooldown <= 0f)
                {
                    float vol = Math.Clamp(speed * 0.45f, 0.08f, 0.32f);
                    float pitch = Math.Clamp(1.05f + speed * 0.25f, 0.9f, 1.5f);
                    PlayPartSound(player, "MetalSlideTick", vol, pitch);
                    _scrapeCooldown = 0.08f;
                }
                if (held.At >= travel - 0.002f)
                {
                    if (!_hitMax)
                    {
                        _hitMax = true;
                        PlayPartSound(player, isMag ? "MagazineOut" : isSlide ? "SlideBack" : "GunClick", 0.75f, 1f);
                    }
                }
                else _hitMax = false;

                if (held.At <= 0.002f)
                {
                    if (!_hitMin)
                    {
                        _hitMin = true;
                        PlayPartSound(player, isMag ? "MagazineIn" : isSlide ? "SlideForward" : "GunClick", 0.85f, 1f);
                        // Direct magazine drag-to-insert: pushing the magazine all the way home seats it immediately!
                        if (isMag && player.Has<MagazineHandlingComponent>())
                        {
                            _dragger = Entity.Null;
                            LetGo(player);
                            return;
                        }
                    }
                }
                else _hitMin = false;

                _prevAt = held.At;
            }
            return;
        }
        _dragger = Entity.Null;
        if (!ours && InputActions.IsDown(GameAction.Attack) && CanStay(player))
        {
            // The gun goes down with the hand still on it.
            (held.Stays, held.Over) = (true, 0f);
            return;
        }
        LetGo(player);
    }

    private void PlayPartSound(Entity player, string soundId, float volume, float pitch)
    {
        if (!SkeletonHierarchy.IsAlive(player)) return;
        _sound.PlayOn(player, soundId, volume, pitch);
    }

    /// <summary>A hand that was left on the gun: it lets go when the gun comes up to the eyes again, or when it or the gun is needed.</summary>
    private void Stay(Entity player, float dt)
    {
        ref var held = ref player.Get<HeldPartComponent>();
        held.Seconds += dt;
        held.ButtonUp |= !InputActions.IsDown(GameAction.Attack);
        if (held.Part == HeldPartComponent.Support)
        {
            if (new WeaponView(player).Held != held.Item || !SkeletonHierarchy.IsAlive(held.Item) ||
                HandReachSystem.Busy(player) || InOtherHand(player, held.Item) != Entity.Null ||
                !Asswipe.Shared.Combat.ActRules.CanAct(player)) LetGo(player);
            return;
        }
        if (CloseLookView.Active(player) || !CanStay(player)) LetGo(player);
    }

    private static bool CanStay(Entity player)
    {
        if (!player.Has<HeldFirearmComponent>() || !player.Has<FirearmComponent>() || player.Get<FirearmComponent>() is not { Drawn: true, Busy: false } || HandReachSystem.Busy(player)) return false;
        // The hand is full of something else, except of the magazine that it is putting in.
        return player.Has<MagazineHandlingComponent>() || InOtherHand(player, player.Get<HeldFirearmComponent>().Item) == Entity.Null;
    }

    private void LetGo(Entity player)
    {
        var let = player.Get<HeldPartComponent>();
        RemoveComponent<HeldPartComponent>(player);
        if (let.Part == HeldPartComponent.Support) return;
        if (!player.Has<FirearmComponent>() || !player.Has<HeldFirearmComponent>()) return;
        var gun = player.Get<HeldFirearmComponent>().Item;
        if (!SkeletonHierarchy.IsAlive(gun)) return;
        if (let.Part >= 0 && let.At > 0.004f && Proto.TryIndex<WeaponDefinitionPrototype>(gun.Get<WeaponItemComponent>().Weapon)?.Mechanism is { } mech)
        {
            bool isSlide = let.Part == mech.IndexOf(mech.Handle);
            if (isSlide || mech.Parts[let.Part].Spring > 0f)
                PlayPartSound(player, isSlide ? "SlideForward" : "GunClick", 0.7f, 1f);
        }
        var ev = new WeaponPartReleasedEvent(player, gun, let.Part, let.At);
        EventBus.Raise(gun, ref ev);
    }

    /// <summary>
    /// The gun's place without the pull on it (<see cref="WeaponTugComponent"/>). The mouse is measured against that: if the gun gave way under
    /// its own measure, it would shake.
    /// </summary>
    private static void Still(Entity player, WeaponDefinitionPrototype def, ref Vector3D<double> origin, ref Quaternion turn)
    {
        if (!player.Has<FirearmViewComponent>() || player.Get<FirearmViewComponent>() is not { Close: > 0f } view) return;
        var grip = def.FindSocket(WeaponSocketKind.Grip)?.Position ?? Vector3.Zero;
        if (NaturalWeaponsComponent.WieldsLeft(player)) grip = WeaponPlacementSystem.FlipX(grip);
        turn = view.StillRotation;
        origin = view.StillPosition - Vector3.Transform(grip, turn).ToDouble();
    }

    /// <summary>The gun that is up to the eyes, and where it was last drawn.</summary>
    public bool TryGun(Entity player, out Entity gun, out WeaponDefinitionPrototype def, out Vector3D<double> origin, out Quaternion turn)
    {
        (gun, def, origin, turn) = (Entity.Null, null!, default, Quaternion.Identity);
        if (!SkeletonHierarchy.IsAlive(player) || !CloseLookView.Active(player) || HandReachSystem.BusyNonSwitch(player)) return false;
        var looking = player.Get<LookingCloselyComponent>();
        gun = looking.Item;
        if (looking.Raised < Up || !SkeletonHierarchy.IsAlive(gun) || new WeaponView(player).Held != gun ||
            Proto.TryIndex<WeaponDefinitionPrototype>(gun.Get<WeaponItemComponent>().Weapon) is not { } found) return false;
        def = found;
        foreach (var placed in _held.Placed(player))
        {
            if (placed.Where != WeaponPlacementSystem.Where.InHand || placed.Weapon != def.ID) continue;
            (origin, turn) = (placed.Position, placed.Rotation);
            return true;
        }
        return false;
    }

    public static Entity InOtherHand(Entity player, Entity gun) =>
        HandsSystem.All(player).Select(HandsSystem.Held).FirstOrDefault(i => i != Entity.Null && i != gun, Entity.Null);

    /// <summary>The parts that hands work, where they are now in the gun's frame.</summary>
    public IReadOnlyList<WeaponPartHandles.Handle> Parts(Entity player, Entity gun, WeaponDefinitionPrototype def)
    {
        _handles.Clear();
        if (InOtherHand(player, gun) == Entity.Null && HandsSystem.All(player).Any(HandsSystem.Free))
            foreach (var support in def.Sockets.Where(s => s.Kind == WeaponSocketKind.SupportHand))
                _handles.Add(new WeaponPartHandles.Handle(HeldPartComponent.Support, support.Position, Vector3.UnitZ));
        if (!player.Has<FirearmComponent>() || def.Mechanism is not { } m || _rigs.ModelOf(def) is not { } model || player.Get<FirearmComponent>() is not { Mechanism: { } state } f) return _handles;
        WeaponPartHandles.Collect(model, m, state.X, _handles);
        bool magazine = f.MagazineInserted || m.HasCylinder || InOtherHand(player, gun) is var other && other != Entity.Null && other.Has<MagazineItemComponent>()
            && MagazineHandlingSystem.MagazineFits(Proto, other, other.Get<MagazineItemComponent>(), def);
        _handles.RemoveAll(h => h.Part >= 0 && (!MechanismHandling.CanTake(f, m, h.Part) || h.Part == m.IndexOf(m.Magazine) && !magazine));
        // An empty hand can hold the gun where it is supported.
        return _handles;
    }

    private string? _supportName;

    private bool NearestPart(Entity player, Entity gun, WeaponDefinitionPrototype def, Vector3D<double> origin, Quaternion turn, ref float reach)
    {
        bool found = false;
        foreach (var handle in Parts(player, gun, def))
        {
            var at = NaturalWeaponsComponent.WieldsLeft(player) ? WeaponPlacementSystem.FlipX(handle.At) : handle.At;
            if (!Closer(origin + Vector3.Transform(at, turn).ToDouble(), ref reach)) continue;
            (found, _handle) = (true, handle);
            if (handle.Part == HeldPartComponent.Support)
                _supportName = def.Sockets.First(s => s.Kind == WeaponSocketKind.SupportHand && s.Position == handle.At).Name;
        }
        return found;
    }

    private WeaponSocketDefinition? NearestWell(Entity player, Entity gun, WeaponDefinitionPrototype def, Vector3D<double> origin, Quaternion turn, ref float reach) =>
        InOtherHand(player, gun) != Entity.Null && def.FindSocket(WeaponSocketKind.Magazine) is { } well &&
        Closer(origin + Vector3.Transform(well.Position, turn).ToDouble(), ref reach) ? well : null;

    /// <summary>Whether the cursor's line passes a point closer than <paramref name="reach"/>, which then becomes that near.</summary>
    private static bool Closer(Vector3D<double> at, ref float reach)
    {
        if (!EditorViewport.TryMouseRay(out var eye, out var ray)) return false;
        float off = Vector3.Cross(Vector3.Normalize(ray), (at - eye).ToFloat()).Length();
        if (off >= reach) return false;
        reach = off;
        return true;
    }
}
