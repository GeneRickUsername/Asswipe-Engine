using Asswipe.Shared.Items;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Inventory;

public readonly record struct GridEntry(Entity Item, int X, int Y, int W, int H);

