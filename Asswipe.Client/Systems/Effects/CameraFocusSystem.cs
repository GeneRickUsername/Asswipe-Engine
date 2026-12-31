using System.Numerics;
using Silk.NET.Maths;
using Arch.Core.Extensions;
using Asswipe.Client.Context;
using Asswipe.Client.Graphics.Effects;
using Asswipe.Client.Systems.Movement;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Graphics;
using Asswipe.Shared.Components.Player;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Graphics;
using Asswipe.Shared.Systems.Space;

namespace Asswipe.Client.Systems.Effects;

/// <summary>
/// Focuses the camera on what is in the middle of the picture. What is far behind that gets a little soft, and while aiming down sights
/// everything nearer or further does more.
/// </summary>
public sealed class CameraFocusSystem : EntitySystem
{
    [Dependency] private PictureEffectsPass _effects = default!;
    [Dependency] private GraphicsSettingsSystem _settings = default!;
    [Dependency] private AimCameraSystem _aim = default!;
    [Dependency] private ShipSystem _ships = default!;

    /// <summary>What it focuses on is at most this far away (m), also when that is the sky.</summary>
    public const float Furthest = 300f;

    /// <summary>How far away it is focused (m), and how much of the way it is to aiming down sights.</summary>
    public float Distance { get; private set; } = 10f;
    public float Aiming { get; private set; }
    /// <summary>Keeps the focus as it says instead (cutscenes, tests).</summary>
    public Vector4? Held { get; set; }

    public override ExecutionPhase Phase => ExecutionPhase.Render;
    public override int Order => -3;

    public override void Update(float deltaTime)
    {
        if (!_settings.Current.DepthOfField)
        {
            _effects.Focus = Vector4.Zero;
            return;
        }
        var rules = Proto.TryIndex<PictureEffectsPrototype>(PictureEffectsPrototype.DefaultId) ?? new PictureEffectsPrototype();
        var (eye, way) = (RenderFrameContext.Eye, RenderFrameContext.CameraForward);
        Entity player = _aim.Active && _aim.Player.IsAlive() ? _aim.Player : Entity.Null;
        float seen = SampleOpaqueFocusDistance(eye, way);
        if (Core.CharacterQuery != null && Core.CharacterQuery(eye, way, seen, player, out float body)) seen = body;

        // Eyes adapt by how many times further it is, not by metres.
        float step = 1f - MathF.Exp(-deltaTime / MathF.Max(rules.FocusTime, 0.01f));
        Distance = MathF.Exp(float.Lerp(MathF.Log(Distance), MathF.Log(MathF.Max(seen, 0.3f)), step));
        bool aims = player != Entity.Null && player.Has<AimComponent>() && player.Get<AimComponent>().Aiming;
        bool usingOptic = aims && player.Has<Asswipe.Shared.Components.Combat.NaturalWeaponsComponent>()
            && new Asswipe.Shared.Components.Combat.WeaponView(player).Held is var held
            && SkeletonHierarchy.IsAlive(held)
            && Asswipe.Client.Systems.Combat.WeaponPlacementSystem.TryGetAttachment(held, Asswipe.Shared.Components.Weapons.WeaponAttachmentKind.Optic, out _);
        Aiming = float.Lerp(Aiming, aims ? 1f : 0f, step);
        _effects.Focus = Held ?? Of(rules, Distance, Aiming, usingOptic);
    }

    /// <summary>Raycasts for camera focus while stepping right through transparent glass blocks and glass meshes so looking through windows never blurs the background.</summary>
    private float SampleOpaqueFocusDistance(Vector3D<double> eye, Vector3 way)
    {
        if (Core.WorldQuery == null) return Furthest;
        var origin = eye;
        float traveled = 0f;
        for (int bounce = 0; bounce < 6 && traveled < Furthest; bounce++)
        {
            if (!Core.WorldQuery.RaycastWorld(origin, way, Furthest - traveled, out var wall))
                return Furthest;
            traveled += wall.Distance;
            if (!IsGlassHit(wall.Surface, origin + (way * (wall.Distance + 0.02f)).ToDouble()))
                return traveled;
            const float StepPast = 0.18f;
            origin += (way * (wall.Distance + StepPast)).ToDouble();
            traveled += StepPast;
        }
        return Furthest;
    }

    private bool IsGlassHit(Entity surface, Vector3D<double> hitPoint)
    {
        if (surface == Entity.Null || !surface.IsAlive()) return false;
        if (surface.Has<MaterialComponent>() && surface.Get<MaterialComponent>().Slots is { Count: > 0 } slots)
        {
            bool allGlass = true;
            for (int i = 0; i < slots.Count; i++)
                if (slots[i].Type != SurfaceMaterial.Glass) { allGlass = false; break; }
            if (allGlass) return true;
        }
        return false;
    }

    /// <summary>What is sharp, from here to there, and the most blur behind and in front. A lens that is focused far away is so for all that is
    /// further as well, so the stars are sharp when looked at. When aiming through a mounted optical scope, foreground near-blur is suppressed so
    /// the scope housing never bleeds over the magnifying glass lens.</summary>
    public static Vector4 Of(PictureEffectsPrototype rules, float distance, float aiming, bool usingOptic = false)
    {
        float near = 1f - Math.Clamp((distance / Furthest - 0.5f) / 0.4f, 0f, 1f);
        float behind = float.Lerp(rules.BlurBehind, rules.AimBlurBehind * (usingOptic ? 0.35f : 1f), aiming) * near;
        float inFront = usingOptic ? 0f : rules.AimBlurInFront * aiming;
        return new Vector4(distance * rules.SharpFrom, distance * rules.SharpTo, behind, inFront);
    }
}
