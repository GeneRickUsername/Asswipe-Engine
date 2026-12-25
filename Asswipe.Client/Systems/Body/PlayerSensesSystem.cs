using Arch.Core.Extensions;
using Asswipe.Client.Systems.Movement;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Data.Body;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Body;
using Asswipe.Shared.Systems.Body;

namespace Asswipe.Client.Systems.Body;

/// <summary>What the player sees and hears by the eyes and ears of their body. Without a body, as with a free camera, it is all there.</summary>
public sealed class PlayerSensesSystem : EntitySystem
{
    [Dependency] private AimCameraSystem _aim = default!;

    public override ExecutionPhase Phase => ExecutionPhase.PostPhysics;
    public override int Order => 49; // just before SoundSystem places the sounds

    /// <summary>The body whose eyes the camera is, or none.</summary>
    public Entity Body { get; private set; } = Entity.Null;
    public Senses Sight { get; private set; } = Senses.Whole;
    public Senses Hearing { get; private set; } = Senses.Whole;

    public override void Update(float deltaTime)
    {
        var body = _aim.Active && _aim.Player.IsAlive() ? _aim.Player : Entity.Null;
        var rules = Proto.TryIndex<SenseRulesPrototype>(SenseRulesPrototype.DefaultId) ?? new SenseRulesPrototype();
        // Another body's senses are there at once.
        float most = body == Body ? deltaTime / MathF.Max(rules.ChangeTime, 1e-3f) : 1f;
        Body = body;
        Senses Now(OrganKind kind) => body == Entity.Null ? Senses.Whole : BodySenses.Of(body, kind, rules.FullAt);
        Sight = Now(OrganKind.Eye).From(Sight, most);
        Hearing = Now(OrganKind.Ear).From(Hearing, most);
    }
}
