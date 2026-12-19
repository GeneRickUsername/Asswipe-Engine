using Asswipe.Shared.Components.Body;
using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Networking;
using Asswipe.Shared.Components.Player;
using Asswipe.Shared.Components.Weapons;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Movement;
using Asswipe.Shared.Prototypes.Combat;

namespace Asswipe.Shared.Weapons;

/// <summary>A character hit by a server-resolved shot.</summary>
public record struct FirearmHitEvent(Entity Shooter, Entity Target, Vector3 Point, bool Head, float Damage, bool Killed);

