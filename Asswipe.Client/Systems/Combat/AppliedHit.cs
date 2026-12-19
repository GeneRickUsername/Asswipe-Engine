using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Combat;
using Asswipe.Client.Systems.Body;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Physics;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Combat;
using Asswipe.Shared.Physics;
using Asswipe.Shared.Prototypes.Combat;
using Asswipe.Shared.Prototypes.Physics;
using Asswipe.Shared.Weapons;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Combat;

/// <summary>One character hit by <see cref="DamageSystem.Fire"/> or <see cref="DamageSystem.Strike"/>.</summary>
public readonly record struct AppliedHit(CharacterRayHit Hit, DamageResult Result, bool Lethal, DefenseOutcome Defense = DefenseOutcome.None);

