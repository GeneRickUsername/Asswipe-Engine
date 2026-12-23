using System.Numerics;
using Silk.NET.Maths;
using Arch.Core.Extensions;
using Asswipe.Client.Context;
using Asswipe.Client.Graphics.Effects;
using Asswipe.Client.Systems.Movement;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Player;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Graphics;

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
        float seen = Core.WorldQuery != null && Core.WorldQuery.RaycastWorld(eye, way, Furthest, out var wall) ? wall.Distance : Furthest;
        if (Core.CharacterQuery != null && Core.CharacterQuery(eye, way, seen, player, out float body)) seen = body;

        // Eyes adapt by how many times further it is, not by metres.
        float step = 1f - MathF.Exp(-deltaTime / MathF.Max(rules.FocusTime, 0.01f));
        Distance = MathF.Exp(float.Lerp(MathF.Log(Distance), MathF.Log(MathF.Max(seen, 0.3f)), step));
        bool aims = player != Entity.Null && player.Has<AimComponent>() && player.Get<AimComponent>().Aiming;
        Aiming = float.Lerp(Aiming, aims ? 1f : 0f, step);
        _effects.Focus = Held ?? Of(rules, Distance, Aiming);
    }

    /// <summary>What is sharp, from here to there, and the most blur behind and in front. A lens that is focused far away is so for all that is
    /// further as well, so the stars are sharp when looked at.</summary>
    public static Vector4 Of(PictureEffectsPrototype rules, float distance, float aiming)
    {
        float near = 1f - Math.Clamp((distance / Furthest - 0.5f) / 0.4f, 0f, 1f);
        return new Vector4(distance * rules.SharpFrom, distance * rules.SharpTo, float.Lerp(rules.BlurBehind, rules.AimBlurBehind, aiming) * near, rules.AimBlurInFront * aiming);
    }
}
