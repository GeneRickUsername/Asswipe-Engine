using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Components.Networking;
using Asswipe.Shared.Events.Combat;
using Asswipe.Shared.Network.Messages;
using Asswipe.Shared.Prototypes.Combat;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Combat;

/// <summary>What the last parry did (tests, debug).</summary>
public readonly record struct ParryReport(Entity Attacker, Entity Defender, bool Parried, float Quality, float Impulse, float Peak,
    Vector3 Kick, float Recovery, ZoneKind AttackerZone, ZoneKind DefenderZone, ClashResult Clash);

