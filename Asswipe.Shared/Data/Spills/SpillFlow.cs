using Asswipe.Shared.Data.Blocks;

namespace Asswipe.Shared.Data.Spills;

/// <summary>What goes from a patch into the cell next to it in one step: its liquid or its powder.</summary>
internal readonly record struct SpillFlow(SpillPatch From, BlockCell To, double Litres, bool Powder);
