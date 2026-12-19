using System.Globalization;
using System.Numerics;
using System.Text;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.Combat;
using Asswipe.Systems.Physics;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Physics;

namespace Asswipe.Client.Systems.Body;

/// <summary>One line of a character's condition readout (see <see cref="ConditionReadout"/>).</summary>
public readonly record struct ConditionLine(string Key, string Text, ConditionSeverity Severity);

