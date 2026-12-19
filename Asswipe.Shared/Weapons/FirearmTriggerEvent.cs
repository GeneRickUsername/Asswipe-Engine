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

/// <summary>Raised when a trigger press did something (a shot or a click). Origin/Direction are the aim ray.</summary>
public record struct FirearmTriggerEvent(Entity Shooter, TriggerResult Result, Vector3 Origin, Vector3 Direction, string Ammo, int ShotIndex);

