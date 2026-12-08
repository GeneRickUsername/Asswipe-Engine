using Asswipe.Shared.Components.Body;

namespace Asswipe.Shared.Events.Combat;

/// <summary>BodySystem routed damage into an organ (<paramref name="Destroyed"/> when this hit took it to 0).</summary>
public record struct OrganDamagedEvent(Entity Owner, Entity Organ, OrganKind Kind, float Damage, float HealthLeft, bool Destroyed);
