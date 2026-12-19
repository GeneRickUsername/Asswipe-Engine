namespace Asswipe.Client.Systems.Body;

/// <summary>One line of a character's condition readout (see <see cref="ConditionReadout"/>).</summary>
public readonly record struct ConditionLine(string Key, string Text, ConditionSeverity Severity);

