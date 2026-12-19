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

/// <summary>How bad a condition line is: picks its colour on the overhead tag.</summary>
public enum ConditionSeverity : byte { Info = 0, Mild, Serious, Critical }

